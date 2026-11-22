using System.Buffers;
using System.Net.WebSockets;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Worker;

/// <summary>Streams Twelve Data ticks, closes UTC candles, and repairs closed 15-minute gaps through REST.</summary>
public sealed class TwelveDataQuoteWorker(
    IServiceScopeFactory scopes,
    IConfiguration configuration,
    TwelveDataLiveQuoteStore liveQuotes,
    TwelveDataSubscriptionState subscriptions,
    TwelveDataCandleAggregator aggregator,
    LiveReferenceQuoteBuffer liveReferenceQuotes,
    TwelveDataRestOptions restOptions,
    TimeProvider clock,
    ILogger<TwelveDataQuoteWorker> logger) : BackgroundService
{
    private static readonly string[] Symbols = TwelveDataSymbols.SupportedInternalSymbols.ToArray();
    private readonly TimeSpan heartbeat = TimeSpan.FromSeconds(
        Math.Clamp(configuration.GetValue("TwelveData:HeartbeatSeconds", 10), 5, 60));
    private readonly TimeSpan reconnectMaximum = TimeSpan.FromSeconds(
        Math.Clamp(configuration.GetValue("TwelveData:ReconnectMaxSeconds", 60), 2, 300));
    private readonly TimeSpan inboundTimeout = TimeSpan.FromSeconds(
        Math.Clamp(configuration.GetValue("TwelveData:InboundTimeoutSeconds", 90), 30, 300));
    private readonly int recoveryLookbackHours = Math.Clamp(
        configuration.GetValue("TwelveData:RecoveryLookbackHours", 24), 1, 168);
    private readonly TimeSpan provisioningGrace = TimeSpan.FromSeconds(Math.Clamp(
        configuration.GetValue("ForexAutomation:CreationGraceSeconds", 180), 30, 300));
    private readonly string providerApiKey = configuration["TwelveData:ApiKey"]?.Trim() ?? string.Empty;
    private readonly List<QuoteCandle> unpersisted = new();
    private readonly HashSet<TwelveDataCandleRecoveryWindow> incomplete = new();
    private readonly TwelveDataRecoveryCursor recoveryCursor = new(Math.Clamp(
        configuration.GetValue("TwelveData:RecoveryLookbackHours", 24), 1, 168));
    private readonly TwelveDataHistoricalSessionConfirmations historicalConfirmations = new(Math.Clamp(
        configuration.GetValue("TwelveData:RecoveryLookbackHours", 24), 1, 168));
    private DateTimeOffset? lastIncompleteRecoveryStart;
    private DateTimeOffset? lastSubscriptionHealthWriteAttemptAt;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("ForexAutomation:Enabled", false))
            return;

        var baseAddress = ReadWebSocketAddress(configuration);
        var connectionAddress = WithApiKey(baseAddress, configuration["TwelveData:ApiKey"]!);
        var backoff = new TwelveDataReconnectBackoff(reconnectMaximum);
        var recovery = RunRecoveryLoopAsync(stoppingToken);
        string? sessionFailure = null;

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await RunConnectionAsync(connectionAddress, backoff, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception)
                {
                    sessionFailure = $"{exception.GetType().Name}: {exception.Message}";
                    logger.LogWarning("Twelve Data WebSocket session ended ({FailureType}); reconnecting",
                        exception.GetType().Name);
                }
                finally
                {
                    aggregator.EndSession(clock.GetUtcNow().ToUniversalTime());
                    subscriptions.MarkDisconnected();
                    if (stoppingToken.IsCancellationRequested)
                    {
                        using var shutdownWrite = new CancellationTokenSource(
                            ReferenceSubscriptionHealthPolicy.ShutdownWriteTimeout);
                        await RecordSubscriptionHealthAsync(sessionFailure ?? "Worker is stopping.",
                            shutdownWrite.Token, force: true);
                    }
                    else
                    {
                        await RecordSubscriptionHealthAsync(sessionFailure, stoppingToken, force: true);
                    }
                    sessionFailure = null;
                }

                await Task.Delay(backoff.NextDelay(), clock, stoppingToken);
            }
        }
        finally
        {
            try { await recovery; }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        }
    }

    private async Task RunConnectionAsync(Uri address, TwelveDataReconnectBackoff backoff,
        CancellationToken stoppingToken)
    {
        using var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = heartbeat;
        using (var timeout = new CancellationTokenSource(restOptions.Timeout, clock))
        using (var connect = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, timeout.Token))
            await socket.ConnectAsync(address, connect.Token);
        var connectionStartedAt = clock.GetUtcNow().ToUniversalTime();
        aggregator.BeginSession(connectionStartedAt, Symbols);
        subscriptions.BeginConnection(Symbols);
        await SendTextAsync(socket, TwelveDataWebSocketActions.Subscribe(Symbols), stoppingToken);

        using var sessionCancellation = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var receive = ReceiveAsync(socket, backoff, sessionCancellation.Token);
        var heartbeats = SendHeartbeatsAsync(socket, sessionCancellation.Token);
        var persistence = PersistClosedCandlesAsync(sessionCancellation.Token);
        var completed = await Task.WhenAny(receive, heartbeats, persistence);
        sessionCancellation.Cancel();

        try { await Task.WhenAll(receive, heartbeats, persistence); }
        catch (OperationCanceledException) when (sessionCancellation.IsCancellationRequested && completed.IsCompletedSuccessfully) { }
        await completed;
    }

    private async Task ReceiveAsync(ClientWebSocket socket, TwelveDataReconnectBackoff backoff,
        CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(16_384);
        try
        {
            using var message = new MemoryStream();
            while (!cancellationToken.IsCancellationRequested)
            {
                using var inboundCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                inboundCancellation.CancelAfter(inboundTimeout);
                ValueWebSocketReceiveResult result;
                try
                {
                    result = await socket.ReceiveAsync(buffer.AsMemory(), inboundCancellation.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested &&
                                                        inboundCancellation.IsCancellationRequested)
                {
                    throw new WebSocketException("Twelve Data WebSocket produced no inbound activity before the liveness deadline.");
                }
                if (result.MessageType == WebSocketMessageType.Close)
                    throw new WebSocketException("Twelve Data closed the WebSocket session.");
                if (result.MessageType != WebSocketMessageType.Text)
                    continue;
                if (message.Length + result.Count > 128_000)
                    throw new WebSocketException("Twelve Data sent an oversized WebSocket message.");

                message.Write(buffer, 0, result.Count);
                if (!result.EndOfMessage) continue;
                var json = Encoding.UTF8.GetString(message.GetBuffer(), 0, checked((int)message.Length));
                message.SetLength(0);
                var parsed = TwelveDataWebSocketParser.Parse(json);
                var receivedAt = clock.GetUtcNow().ToUniversalTime();
                if (parsed.Message is TwelveDataPriceEvent or TwelveDataHeartbeatEvent)
                    await RefreshSubscriptionHealthLeaseAsync(receivedAt, cancellationToken);
                TwelveDataLiveQuoteIngestion.TryRecord(
                    parsed, receivedAt, liveQuotes, aggregator, liveReferenceQuotes);
                switch (parsed.Message)
                {
                    case TwelveDataPriceEvent:
                        break;
                    case TwelveDataSubscribeStatusEvent status:
                        aggregator.ActivateSession(receivedAt);
                        subscriptions.Apply(status, receivedAt);
                        backoff.Reset();
                        var snapshot = subscriptions.Snapshot();
                        logger.LogInformation(
                            "Twelve Data subscription result: {Active} active, {Failed} REST fallback",
                            snapshot.ActiveSymbols.Count, snapshot.FailedSymbols.Count);
                        await RecordSubscriptionHealthAsync(null, cancellationToken, force: true);
                        break;
                    case TwelveDataHeartbeatEvent:
                        break;
                    case TwelveDataErrorEvent error:
                        throw new WebSocketException($"Twelve Data reported WebSocket error code {error.Code ?? "unknown"}.");
                    default:
                        logger.LogWarning("Ignored an invalid Twelve Data WebSocket message: {Reason}", parsed.Error);
                        break;
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// Mirrors the in-memory subscription state into the database. The subscription lives in this process, so without
    /// the mirror a provider that cannot stream a symbol would degrade it to REST invisibly to operators. A failure to
    /// write is logged and dropped: observability must never take the quote stream down.
    /// </summary>
    private bool ShouldRefreshSubscriptionHealthLease(DateTimeOffset receivedAt)
    {
        var snapshot = subscriptions.Snapshot();
        return ReferenceSubscriptionHealthPolicy.ShouldRefresh(
            snapshot.Connected, snapshot.PendingSymbols.Count, lastSubscriptionHealthWriteAttemptAt, receivedAt);
    }

    private Task RefreshSubscriptionHealthLeaseAsync(DateTimeOffset receivedAt,
        CancellationToken cancellationToken)
    {
        if (!ShouldRefreshSubscriptionHealthLease(receivedAt))
            return Task.CompletedTask;
        return RecordSubscriptionHealthAsync(null, cancellationToken, force: false);
    }

    private async Task RecordSubscriptionHealthAsync(string? failureReason, CancellationToken cancellationToken,
        bool force)
    {
        if (cancellationToken.IsCancellationRequested) return;
        var snapshot = subscriptions.Snapshot();
        var now = clock.GetUtcNow().ToUniversalTime();
        if (!force && lastSubscriptionHealthWriteAttemptAt is { } last &&
            now - last < ReferenceSubscriptionHealthPolicy.RefreshInterval) return;
        lastSubscriptionHealthWriteAttemptAt = now;
        var safeFailureReason = ReferenceSubscriptionHealthPolicy.RedactFailureReason(
            failureReason, providerApiKey);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
            var health = await db.ReferenceSubscriptionHealth
                .SingleOrDefaultAsync(x => x.Provider == ReferenceSubscriptionProviders.TwelveData, cancellationToken);
            if (health is null)
            {
                health = ReferenceSubscriptionHealth.Create(ReferenceSubscriptionProviders.TwelveData, now);
                db.ReferenceSubscriptionHealth.Add(health);
            }

            if (snapshot.Connected)
                health.RecordAcknowledgement(snapshot.ActiveSymbols,
                    snapshot.FailedSymbols.Concat(snapshot.PendingSymbols), now);
            else
                health.RecordDisconnected(safeFailureReason, now);

            await db.SaveChangesAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not record the Twelve Data subscription health");
        }
    }

    private async Task SendHeartbeatsAsync(ClientWebSocket socket, CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(heartbeat, clock);
        while (await timer.WaitForNextTickAsync(cancellationToken))
            await SendTextAsync(socket, TwelveDataWebSocketActions.Heartbeat(), cancellationToken);
    }

    private async Task PersistClosedCandlesAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), clock);
        while (await timer.WaitForNextTickAsync(cancellationToken))
        {
            var now = clock.GetUtcNow().ToUniversalTime();
            var drained = aggregator.DrainClosedWithCompleteness(now - LiveReferenceQuoteFreshness.MaximumPastAge);
            unpersisted.AddRange(drained.Candles);
            incomplete.UnionWith(drained.RecoveryWindows);
            var oldest = now.AddHours(-recoveryLookbackHours);
            incomplete.RemoveWhere(window => window.WindowEnd <= oldest);
            unpersisted.RemoveAll(candle => candle.WindowEnd <= oldest);
            if (unpersisted.Count == 0 && incomplete.Count == 0) continue;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
                if (unpersisted.Count > 0)
                {
                    await QuoteCandlePersistence.PersistAsync(db, unpersisted, cancellationToken);
                    await PersistRollupsAsync(db, unpersisted, now, cancellationToken);
                    unpersisted.Clear();
                }
                if (TwelveDataRecoveryPlanner.CanRunBackgroundRecovery(
                        TwelveDataRecoveryPlanner.IsProvisioningGrace(now, provisioningGrace),
                        await HasPendingForexResolutionAsync(db, cancellationToken)))
                    await RecoverIncompleteCandlesAsync(scope.ServiceProvider, db, now, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception exception)
            {
                // Keep immutable finalized candles queued; retrying is safe because persistence is conflict-free.
                logger.LogError(exception, "Failed to persist a finalized Twelve Data candle batch");
            }
        }
    }

    private async Task RecoverIncompleteCandlesAsync(IServiceProvider services, PredictionMarketDbContext db,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        var eligible = incomplete.Where(window => window.WindowEnd + restOptions.StabilityDelay <= now).ToArray();
        var selectedStart = TwelveDataRecoveryPlanner.SelectNextWindow(
            eligible.Select(window => window.WindowStart), lastIncompleteRecoveryStart);
        if (selectedStart is null) return;
        lastIncompleteRecoveryStart = selectedStart;
        var group = eligible.Where(window => window.WindowStart == selectedStart.Value).ToArray();

        var requested = group.Select(window => window.Symbol).Distinct(StringComparer.Ordinal)
            .Take(Math.Max(1, restOptions.CreditsPerMinute - 1)).ToArray();
        var windowStart = group[0].WindowStart;
        var windowEnd = group[0].WindowEnd;
        var recovery = await services.GetRequiredService<TwelveDataRestClient>()
            .FetchBackgroundAvailable15MinutesAsync(requested, windowStart, windowEnd, cancellationToken);
        var confirmedSymbols = TwelveDataRecoveryPlanner.ConfirmedAvailableSymbols(
            recovery.Data, windowStart, windowEnd);
        if (confirmedSymbols.Count == 0) return;

        var candles = QuoteCandlePersistence.FromBars(
            recovery.Data.Series.Where(series => confirmedSymbols.Contains(series.Key)).SelectMany(series => series.Value), now);
        if (candles.Count > 0)
        {
            await QuoteCandlePersistence.PersistAsync(db, candles, cancellationToken);
            await PersistRollupsAsync(db, candles, now, cancellationToken);
        }
        // A valid empty response is authoritative for a closed interval. A single returned bar is
        // acknowledged only after its immutable DB write succeeds; provider errors remain queued.
        TwelveDataRecoveryPlanner.ConfirmIncompleteWindow(
            incomplete, recovery.Data, windowStart, windowEnd);
    }

    private async Task RunRecoveryLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), clock);
        var runImmediately = true;
        while (!cancellationToken.IsCancellationRequested &&
               (runImmediately || await timer.WaitForNextTickAsync(cancellationToken)))
        {
            runImmediately = false;
            try { await RecoverOneClosedHourAsync(cancellationToken); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception exception)
            {
                logger.LogWarning("Twelve Data REST gap recovery iteration failed ({FailureType})",
                    exception.GetType().Name);
            }
        }
    }

    private async Task RecoverOneClosedHourAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().ToUniversalTime();
        if (TwelveDataRecoveryPlanner.IsProvisioningGrace(now, provisioningGrace)) return;
        var closedHourEnd = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero);
        if (closedHourEnd == DateTimeOffset.MinValue) return;
        historicalConfirmations.Prune(closedHourEnd);
        // These are already-closed DB gaps, not live fallback. Repair all desired symbols so a process crash
        // cannot strand an otherwise-active WS symbol after the new connection becomes healthy.
        var recoverySymbols = TwelveDataRecoveryPlanner.SelectClosedGapSymbols(Symbols);
        if (recoverySymbols.Count == 0) return;

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        if (!TwelveDataRecoveryPlanner.CanRunBackgroundRecovery(
                provisioningGrace: false,
                pendingForexResolution: await HasPendingForexResolutionAsync(db, cancellationToken)))
            return;
        for (var scanned = 0; scanned < recoveryLookbackHours; scanned++)
        {
            var offset = recoveryCursor.NextOffset();
            var start = closedHourEnd.AddHours(-offset);
            var end = start.AddHours(1);
            var counts = await db.QuoteCandles.AsNoTracking()
                .Where(x => x.Provider == "twelvedata" && x.Interval == "15m" &&
                            x.WindowStart >= start && x.WindowStart < end && recoverySymbols.Contains(x.Symbol))
                .GroupBy(x => x.Symbol)
                .Select(group => new { Symbol = group.Key, Count = group.Count() })
                .ToDictionaryAsync(x => x.Symbol, x => x.Count, StringComparer.Ordinal, cancellationToken);
            var missing = recoverySymbols.Where(symbol =>
                !historicalConfirmations.IsConfirmed(symbol, start) &&
                (!counts.TryGetValue(symbol, out var count) || count != 4))
                .Take(Math.Max(1, restOptions.CreditsPerMinute - 1)).ToArray();
            if (missing.Length == 0) continue;

            var rest = scope.ServiceProvider.GetRequiredService<TwelveDataRestClient>();
            var recovered = await rest.FetchBackgroundAvailable15MinutesAsync(
                missing, start, end, cancellationToken);
            var confirmedSymbols = TwelveDataRecoveryPlanner.ConfirmedAvailableSymbols(
                recovered.Data, start, end);
            var bars = recovered.Data.Series
                .Where(series => confirmedSymbols.Contains(series.Key))
                .SelectMany(series => series.Value)
                .ToArray();
            if (bars.Length > 0)
            {
                var candles = QuoteCandlePersistence.FromBars(bars, now);
                await QuoteCandlePersistence.PersistAsync(db, candles, cancellationToken);
                await PersistRollupsAsync(db, candles, now, cancellationToken);
                logger.LogInformation("Recovered {CandleCount} Twelve Data 15m candles for {SymbolCount} symbols",
                    candles.Count, confirmedSymbols.Count);
            }
            // Empty/sparse valid series are authoritative session evidence. Mark them only after all
            // returned immutable bars are safely persisted; real provider errors stay unconfirmed.
            historicalConfirmations.ConfirmAvailable(recovered.Data, start, end, closedHourEnd);
            return; // one fair, credit-bounded historical batch attempt per UTC minute
        }
    }

    private static async Task PersistRollupsAsync(PredictionMarketDbContext db,
        IReadOnlyCollection<QuoteCandle> baseCandles, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var targets = (from candle in baseCandles
                       from interval in new[] { "1h", "4h", "1d", "1mo" }
                       let start = QuoteCandleRollup.WindowStartFor(interval, candle.WindowStart)
                       where QuoteCandle.WindowEndFor(interval, start) <= now
                       select (candle.Provider, candle.Symbol, Interval: interval, Start: start))
            .Distinct().ToArray();
        var rollups = new List<QuoteCandle>();
        foreach (var target in targets)
        {
            var end = QuoteCandle.WindowEndFor(target.Interval, target.Start);
            var inputs = await db.QuoteCandles.AsNoTracking()
                .Where(x => x.Provider == target.Provider && x.Symbol == target.Symbol && x.Interval == "15m" &&
                            x.WindowStart >= target.Start && x.WindowStart < end)
                .OrderBy(x => x.WindowStart)
                .ToListAsync(cancellationToken);
            var rollup = QuoteCandleRollup.Build(target.Interval, target.Start, inputs, now);
            if (rollup is not null) rollups.Add(rollup);
        }
        await QuoteCandlePersistence.PersistAsync(db, rollups, cancellationToken);
    }

    private static Task<bool> HasPendingForexResolutionAsync(PredictionMarketDbContext db,
        CancellationToken cancellationToken) =>
        db.HourlyMarketJobs.AsNoTracking().AnyAsync(job =>
            job.Status == PredictionMarket.Domain.Common.HourlyMarketJobStatus.AwaitingCandle &&
            db.Markets.Any(market => market.Id == job.MarketId && market.SourceProvider == "twelvedata"),
            cancellationToken);

    public static Uri ReadWebSocketAddress(IConfiguration settings)
    {
        var raw = settings["TwelveData:WebSocketUrl"]?.Trim() ??
                  "wss://ws.twelvedata.com/v1/quotes/price";
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var parsed))
            throw new InvalidOperationException("TwelveData:WebSocketUrl must be the official credential-free endpoint.");
        try { return TwelveDataEndpoints.ValidateWebSocketBaseAddress(parsed); }
        catch (ArgumentException exception)
        {
            throw new InvalidOperationException(
                "TwelveData:WebSocketUrl must be the official credential-free endpoint.", exception);
        }
    }

    private static Uri WithApiKey(Uri address, string apiKey)
    {
        var builder = new UriBuilder(address) { Query = $"apikey={Uri.EscapeDataString(apiKey)}" };
        return builder.Uri;
    }

    private async Task SendTextAsync(ClientWebSocket socket, string value, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(restOptions.Timeout, clock);
        using var send = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        await socket.SendAsync(Encoding.UTF8.GetBytes(value), WebSocketMessageType.Text, true, send.Token);
    }
}
