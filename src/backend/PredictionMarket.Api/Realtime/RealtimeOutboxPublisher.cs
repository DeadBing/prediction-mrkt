using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Branding;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api.Realtime;

public sealed record RealtimeEventEnvelope(long Sequence, string Type, JsonElement Payload, DateTimeOffset OccurredAt);

public sealed class RealtimeOutboxPublisher(
    IServiceScopeFactory scopes,
    IHubContext<MarketHub> hub,
    IConfiguration configuration,
    TimeProvider clock,
    ILogger<RealtimeOutboxPublisher> logger) : BackgroundService
{
    private const int BatchSize = 100;
    private const int DefaultMaxAttempts = 5;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var pollMilliseconds = Math.Clamp(configuration.GetValue("Realtime:OutboxPollMilliseconds", 250), 50, 10_000);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var published = await PublishBatchAsync(stoppingToken);
                if (published == 0) await Task.Delay(pollMilliseconds, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            catch (Exception exception)
            {
                logger.LogError(exception, "Realtime outbox publisher iteration failed");
                await Task.Delay(pollMilliseconds, stoppingToken);
            }
        }
    }

    internal async Task<int> PublishBatchAsync(CancellationToken cancellationToken)
    {
        var maxAttempts = Math.Clamp(configuration.GetValue("Realtime:OutboxMaxAttempts", DefaultMaxAttempts), 1, 100);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        var lease = Guid.NewGuid();
        var now = clock.GetUtcNow();
        var messages = await ClaimBatchAsync(db, lease, now, maxAttempts, cancellationToken);
        if (messages.Count == 0) return 0;

        // The lease outlives the send budget. A crashed publisher leaves a retriable claim and the
        // sequence in the envelope lets a reconnected client deduplicate at-least-once delivery.
        var sendUntil = now.AddSeconds(20);
        var outcomes = new Dictionary<Guid, string?>();
        foreach (var message in messages)
        {
            if (clock.GetUtcNow() >= sendUntil) break;
            using var sendTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            sendTimeout.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                using var payload = JsonDocument.Parse(PredictionMarket.Application.Automation.FootballEvidenceRedaction.Json(message.PayloadJson));
                var envelope = new RealtimeEventEnvelope(message.Sequence, message.Type, ClientPayload(message, payload.RootElement), message.OccurredAt);
                await PublishAsync(db, message, envelope, sendTimeout.Token);
                outcomes[message.Id] = null;
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested)
            {
                outcomes[message.Id] = error.Message;
                if (message.Attempts + 1 >= maxAttempts)
                {
                    logger.LogCritical(error, "Realtime outbox message {Id} reached its dead-letter threshold", message.Id);
                    continue;
                }
                logger.LogError(error, "Realtime outbox message {Id} will retry after backoff", message.Id);
                break;
            }
        }
        return await FinishBatchAsync(db, lease, outcomes, clock.GetUtcNow(), cancellationToken);
    }

    private static async Task<List<OutboxMessage>> ClaimBatchAsync(PredictionMarketDbContext db, Guid lease,
        DateTimeOffset now, int maxAttempts, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Lock in sequence order. Every sender sees the earliest outstanding claim or delayed retry
        // before claiming later messages. No network operation runs inside this transaction.
        var pending = db.Database.IsNpgsql()
            ? await db.OutboxMessages.FromSqlInterpolated($"""
                SELECT * FROM outbox_messages WHERE "ProcessedAt" IS NULL AND "Attempts" < {maxAttempts}
                ORDER BY "Sequence" LIMIT {BatchSize} FOR UPDATE
                """).ToListAsync(ct)
            : await db.OutboxMessages.Where(x => x.ProcessedAt == null && x.Attempts < maxAttempts)
                .OrderBy(x => x.Sequence).Take(BatchSize).ToListAsync(ct);
        var claimed = pending.TakeWhile(x => x.NextDispatchAt is null || x.NextDispatchAt <= now).ToList();
        foreach (var message in claimed) message.ClaimDispatch(lease, now.AddMinutes(1));
        if (claimed.Count > 0) await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return claimed;
    }

    private static async Task<int> FinishBatchAsync(PredictionMarketDbContext db, Guid lease,
        Dictionary<Guid, string?> outcomes, DateTimeOffset now, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var owned = db.Database.IsNpgsql()
            ? await db.OutboxMessages.FromSqlInterpolated($"""
                SELECT * FROM outbox_messages WHERE "DispatchLeaseId" = {lease} AND "ProcessedAt" IS NULL ORDER BY "Sequence" FOR UPDATE
                """).ToListAsync(ct)
            : await db.OutboxMessages.Where(x => x.DispatchLeaseId == lease && x.ProcessedAt == null).ToListAsync(ct);
        var published = 0;
        foreach (var message in owned)
        {
            message.ReleaseDispatch();
            if (!outcomes.TryGetValue(message.Id, out var error)) continue;
            if (error is null)
            {
                message.MarkProcessed(now);
                published++;
            }
            else
            {
                message.MarkFailed(error);
                message.ReleaseDispatch(now.AddSeconds(Math.Min(300, 5 * (1 << Math.Min(message.Attempts - 1, 6)))));
            }
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return published;
    }

    internal static JsonElement ClientPayload(OutboxMessage message, JsonElement payload)
    {
        if (message.Audience != OutboxAudience.PublicMarket || payload.ValueKind != JsonValueKind.Object ||
            message.Type is not ("market.lifecycle-changed" or "market.resolution-confirmed")) return payload.Clone();
        // Drain old outbox entries through the current public contract without changing audit records.
        if (message.Type == "market.lifecycle-changed" && payload.EnumerateObject().Any(p => p.Name.Equals("incident", StringComparison.OrdinalIgnoreCase)))
        {
            var status = payload.EnumerateObject().FirstOrDefault(p => p.Name.Equals("status", StringComparison.OrdinalIgnoreCase)).Value;
            return JsonSerializer.SerializeToElement(new { marketId = message.MarketId, status = status.ValueKind == JsonValueKind.String ? status.GetString() : null });
        }
        var fields = payload.EnumerateObject().Where(p => p.Name.ToLowerInvariant() is not
            ("confirmedbyuserid" or "proposedbyuserid" or "actoruserid" or "actorid" or "reason"));
        return JsonSerializer.SerializeToElement(fields.ToDictionary(p => p.Name, p => p.Value));
    }

    private Task PublishAsync(PredictionMarketDbContext db, OutboxMessage message, RealtimeEventEnvelope envelope, CancellationToken cancellationToken) => message.Audience switch
    {
        OutboxAudience.PublicMarket when message.MarketId is Guid marketId =>
            hub.Clients.Group(MarketHub.MarketGroup(marketId)).SendAsync("marketEvent", envelope, cancellationToken),
        OutboxAudience.PrivateUser when message.UserId is Guid userId =>
            PublishPrivateAsync(db, userId, envelope, cancellationToken),
        OutboxAudience.System => Task.CompletedTask,
        _ => throw new InvalidOperationException($"Outbox audience target is invalid for message {message.Id}.")
    };

    private async Task PublishPrivateAsync(PredictionMarketDbContext db, Guid userId, RealtimeEventEnvelope envelope, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var sessions = await (from session in db.ClientSessions.AsNoTracking()
                              join user in db.Users on session.UserId equals user.Id
                              join account in db.Accounts on user.AccountId equals account.Id
                              where user.Id == userId && !user.IsBlocked && !account.IsBlocked &&
                                  session.RevokedAt == null && session.ExpiresAt > now &&
                                  (user.WhiteLabelId == WhiteLabel.PlatformId || db.WhiteLabels.Any(label =>
                                      label.Id == user.WhiteLabelId && label.DisabledAt == null && label.Status != WhiteLabelStatus.Suspended))
                              select new { session.Id, AccountId = account.Id, account.PasswordHash }).ToListAsync(ct);
        var groups = sessions.Select(x => MarketHub.PrivateSessionGroup(x.Id, AuthEndpoints.CredentialVersion(x.PasswordHash, x.AccountId))).ToArray();
        if (groups.Length > 0) await hub.Clients.Groups(groups).SendAsync("privateEvent", envelope, ct);
    }
}
