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
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var messages = await db.OutboxMessages
            .FromSqlRaw("""
                SELECT * FROM outbox_messages
                WHERE "ProcessedAt" IS NULL
                ORDER BY "Sequence"
                FOR UPDATE SKIP LOCKED
                LIMIT {0}
                """, BatchSize)
            .ToListAsync(cancellationToken);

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
                logger.LogError(exception, "Realtime outbox message {MessageId} at sequence {Sequence} failed", message.Id, message.Sequence);
                // Preserve delivery order across retries. Later rows remain unprocessed for the next batch.
                break;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return published;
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
