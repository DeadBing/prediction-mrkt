using System.Globalization;
using Microsoft.AspNetCore.SignalR;
using Npgsql;
using PredictionMarket.Infrastructure.Automation;

namespace PredictionMarket.Api.Realtime;

public interface ILiveReferenceQuoteSink
{
    Task SendAsync(LiveReferenceQuote quote, CancellationToken cancellationToken);
}

public sealed record ReferencePriceEvent(string Provider, string Symbol, string At, decimal Price)
{
    public static ReferencePriceEvent From(LiveReferenceQuote quote) => new(
        quote.Provider,
        quote.Symbol,
        quote.At.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
        quote.Price);
}

public sealed class SignalRLiveReferenceQuoteSink(IHubContext<MarketHub> hub) : ILiveReferenceQuoteSink
{
    public Task SendAsync(LiveReferenceQuote quote, CancellationToken cancellationToken) =>
        hub.Clients.Group(MarketHub.ReferenceSymbolGroup(quote.Symbol)).SendAsync(
            "referencePriceEvent",
            ReferencePriceEvent.From(quote),
            cancellationToken);
}

public sealed class PostgresLiveReferenceQuoteListener(
    LiveReferenceQuoteTransportOptions options,
    LiveReferenceQuoteBuffer quotes,
    ILiveReferenceQuoteSink sink,
    TimeProvider clock,
    ILogger<PostgresLiveReferenceQuoteListener> logger) : BackgroundService
{
    private static readonly TimeSpan BroadcastInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaximumReconnectDelay = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled) return;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var listening = ReconnectAsync(lifetime.Token);
        var delivering = DeliverLoopAsync(lifetime.Token);
        await Task.WhenAny(listening, delivering);
        await lifetime.CancelAsync();
        try { await Task.WhenAll(listening, delivering); }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    private async Task ReconnectAsync(CancellationToken stoppingToken)
    {
        var reconnectDelay = TimeSpan.FromSeconds(1);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ListenAsync(stoppingToken);
                reconnectDelay = TimeSpan.FromSeconds(1);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception,
                    "Live reference quote relay listener failed; reconnecting in {DelaySeconds} seconds",
                    reconnectDelay.TotalSeconds);
                await Task.Delay(reconnectDelay, clock, stoppingToken);
                reconnectDelay = TimeSpan.FromSeconds(Math.Min(
                    MaximumReconnectDelay.TotalSeconds, reconnectDelay.TotalSeconds * 2));
            }
        }
    }

    private async Task ListenAsync(CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        connection.Notification += (_, eventArgs) =>
        {
            if (!TryBufferNotification(eventArgs.Channel, eventArgs.Payload, clock.GetUtcNow(), quotes))
            {
                logger.LogWarning("Ignored an invalid live reference quote relay notification");
            }
        };
        await connection.OpenAsync(cancellationToken);
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = $"LISTEN {LiveReferenceQuoteTransportOptions.ChannelName}";
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        logger.LogInformation("Listening for transient live reference quotes");
        while (!cancellationToken.IsCancellationRequested)
            await connection.WaitAsync(cancellationToken);
    }

    private async Task DeliverLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(BroadcastInterval, clock);
        while (await timer.WaitForNextTickAsync(cancellationToken))
        {
            foreach (var quote in quotes.Drain())
            {
                if (!LiveReferenceQuoteFreshness.IsCurrent(quote, clock.GetUtcNow())) continue;
                try
                {
                    await sink.SendAsync(quote, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception exception)
                {
                    logger.LogWarning(exception, "Live reference quote SignalR delivery failed");
                }
            }
        }
    }

    internal static bool TryBufferNotification(
        string channel,
        string payload,
        DateTimeOffset now,
        LiveReferenceQuoteBuffer quotes)
    {
        if (channel != LiveReferenceQuoteTransportOptions.ChannelName ||
            !LiveReferenceQuoteProtocol.TryDeserialize(payload, out var quote) ||
            !LiveReferenceQuoteFreshness.IsCurrent(quote, now))
            return false;
        return quotes.TryRecord(quote);
    }
}
