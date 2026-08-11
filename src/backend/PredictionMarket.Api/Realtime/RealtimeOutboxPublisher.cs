using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Domain.Common;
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
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var messages = await LoadEligibleMessagesAsync(db, maxAttempts, cancellationToken);

        var published = 0;
        foreach (var message in messages)
        {
            try
            {
                using var payloadDocument = JsonDocument.Parse(message.PayloadJson);
                var envelope = new RealtimeEventEnvelope(message.Sequence, message.Type, payloadDocument.RootElement.Clone(), message.OccurredAt);
                await PublishAsync(message, envelope, cancellationToken);
                message.MarkProcessed(clock.GetUtcNow());
                published++;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                message.MarkFailed(exception.Message);
                if (message.Attempts >= maxAttempts)
                {
                    logger.LogCritical(exception,
                        "Realtime outbox message {MessageId} at sequence {Sequence} reached the dead-letter threshold after {Attempts} attempts; later messages will continue",
                        message.Id, message.Sequence, message.Attempts);
                    continue;
                }

                logger.LogError(exception,
                    "Realtime outbox message {MessageId} at sequence {Sequence} failed on attempt {Attempt} of {MaxAttempts}",
                    message.Id, message.Sequence, message.Attempts, maxAttempts);
                // Preserve sequence order while the message remains retryable. Once it reaches the
                // durable dead-letter threshold, later rows may proceed and future batches skip it.
                break;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return published;
    }

    private static Task<List<OutboxMessage>> LoadEligibleMessagesAsync(
        PredictionMarketDbContext db,
        int maxAttempts,
        CancellationToken cancellationToken)
    {
        if (!db.Database.IsRelational())
        {
            // Enables deterministic policy tests without weakening the PostgreSQL locking path.
            return db.OutboxMessages
                .Where(x => x.ProcessedAt == null && x.Attempts < maxAttempts)
                .OrderBy(x => x.Sequence)
                .Take(BatchSize)
                .ToListAsync(cancellationToken);
        }

        return db.OutboxMessages
            .FromSqlRaw("""
                SELECT * FROM outbox_messages
                WHERE "ProcessedAt" IS NULL
                  AND "Attempts" < {0}
                ORDER BY "Sequence"
                FOR UPDATE SKIP LOCKED
                LIMIT {1}
                """, maxAttempts, BatchSize)
            .ToListAsync(cancellationToken);
    }

    private Task PublishAsync(OutboxMessage message, RealtimeEventEnvelope envelope, CancellationToken cancellationToken) => message.Audience switch
    {
        OutboxAudience.PublicMarket when message.MarketId is Guid marketId =>
            hub.Clients.Group(MarketHub.MarketGroup(marketId)).SendAsync("marketEvent", envelope, cancellationToken),
        OutboxAudience.PrivateUser when message.UserId is Guid userId =>
            hub.Clients.Group(MarketHub.PrivateUserGroup(userId)).SendAsync("privateEvent", envelope, cancellationToken),
        OutboxAudience.System => Task.CompletedTask,
        _ => throw new InvalidOperationException($"Outbox audience target is invalid for message {message.Id}.")
    };
}
