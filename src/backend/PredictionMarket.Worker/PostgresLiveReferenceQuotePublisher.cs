using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using PredictionMarket.Infrastructure.Automation;

namespace PredictionMarket.Worker;

/// <summary>
/// Publishes at most one latest Twelve Data quote per symbol and second. The same coalesced sample is upserted
/// into display-only tick history so a reload can redraw the line; that write is not strike or resolution evidence.
/// </summary>
public sealed class PostgresLiveReferenceQuotePublisher(
    LiveReferenceQuoteTransportOptions options,
    LiveReferenceQuoteBuffer quotes,
    TimeProvider clock,
    ILogger<PostgresLiveReferenceQuotePublisher> logger) : BackgroundService
{
    internal static readonly TimeSpan PublishInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaximumReconnectDelay = TimeSpan.FromSeconds(30);
    private DateTimeOffset nextPruneAt = DateTimeOffset.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        NpgsqlConnection? connection = null;
        var reconnectDelay = TimeSpan.FromSeconds(1);
        var nextConnectAt = DateTimeOffset.MinValue;
        using var timer = new PeriodicTimer(PublishInterval, clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                var batch = quotes.Drain();
                if (batch.Count == 0) continue;
                if (clock.GetUtcNow() < nextConnectAt)
                {
                    quotes.Restore(batch);
                    continue;
                }

                var index = 0;
                try
                {
                    if (connection is null || connection.FullState != System.Data.ConnectionState.Open)
                    {
                        if (connection is not null) await connection.DisposeAsync();
                        connection = new NpgsqlConnection(options.ConnectionString);
                        await connection.OpenAsync(stoppingToken);
                    }

                    for (; index < batch.Count; index++)
                    {
                        if (!LiveReferenceQuoteFreshness.IsCurrent(batch[index], clock.GetUtcNow()))
                            continue;
                        await PersistDisplayTickAsync(connection, batch[index], stoppingToken);
                        await NotifyAsync(connection, batch[index], stoppingToken);
                    }

                    await PruneDisplayTicksAsync(connection, stoppingToken);
                    reconnectDelay = TimeSpan.FromSeconds(1);
                    nextConnectAt = DateTimeOffset.MinValue;
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    quotes.Restore(batch, index);
                    if (connection is not null)
                    {
                        await connection.DisposeAsync();
                        connection = null;
                    }
                    nextConnectAt = clock.GetUtcNow() + reconnectDelay;
                    logger.LogWarning(exception,
                        "Live reference quote relay publish failed; reconnecting in {DelaySeconds} seconds",
                        reconnectDelay.TotalSeconds);
                    reconnectDelay = TimeSpan.FromSeconds(Math.Min(
                        MaximumReconnectDelay.TotalSeconds, reconnectDelay.TotalSeconds * 2));
                }
            }
        }
        finally
        {
            if (connection is not null) await connection.DisposeAsync();
        }
    }

    private async Task PersistDisplayTickAsync(
        NpgsqlConnection connection,
        LiveReferenceQuote quote,
        CancellationToken cancellationToken)
    {
        try
        {
            await QuoteDisplayTickPersistence.UpsertAsync(connection, quote, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // A rolling old schema or a transient write must not take the live relay down.
            logger.LogWarning(exception, "Live reference display tick persist failed for {Symbol}", quote.Symbol);
        }
    }

    private async Task PruneDisplayTicksAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().ToUniversalTime();
        if (now < nextPruneAt) return;
        try
        {
            await QuoteDisplayTickPersistence.PruneAsync(connection, now, cancellationToken);
            nextPruneAt = now + TimeSpan.FromMinutes(1);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            nextPruneAt = now + TimeSpan.FromSeconds(30);
            logger.LogWarning(exception, "Live reference display tick prune failed");
        }
    }

    private static async Task NotifyAsync(
        NpgsqlConnection connection,
        LiveReferenceQuote quote,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT pg_notify(@channel, @payload)";
        command.Parameters.AddWithValue("channel", LiveReferenceQuoteTransportOptions.ChannelName);
        command.Parameters.AddWithValue("payload", LiveReferenceQuoteProtocol.Serialize(quote));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
