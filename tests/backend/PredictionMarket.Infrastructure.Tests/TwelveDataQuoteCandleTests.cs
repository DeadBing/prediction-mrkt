using Microsoft.EntityFrameworkCore;
using Npgsql;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class TwelveDataQuoteCandleTests
{
    private static readonly DateTimeOffset Start = new(2028, 2, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Aggregator_uses_utc_half_open_boundaries()
    {
        var aggregator = new TwelveDataCandleAggregator();
        aggregator.Add(Price(Start, 10m));
        aggregator.Add(Price(Start.AddMinutes(14).AddSeconds(59), 11m));
        aggregator.Add(Price(Start.AddMinutes(15), 20m));

        var candle = Assert.Single(aggregator.DrainClosed(Start.AddMinutes(15)));

        Assert.Equal(Start, candle.WindowStart);
        Assert.Equal(Start.AddMinutes(15), candle.WindowEnd);
        Assert.Equal(10m, candle.Open);
        Assert.Equal(11m, candle.Close);
        Assert.Empty(aggregator.DrainClosed(Start.AddMinutes(15)));
        Assert.Equal(20m, Assert.Single(aggregator.DrainClosed(Start.AddMinutes(30))).Open);
    }

    [Fact]
    public void Aggregator_orders_ticks_by_timestamp_and_ignores_duplicates()
    {
        var aggregator = new TwelveDataCandleAggregator();

        Assert.True(aggregator.Add(Price(Start.AddMinutes(10), 3m)));
        Assert.True(aggregator.Add(Price(Start.AddMinutes(2), 1m)));
        Assert.True(aggregator.Add(Price(Start.AddMinutes(8), 4m)));
        Assert.False(aggregator.Add(Price(Start.AddMinutes(10), 3m)));
        var candle = Assert.Single(aggregator.DrainClosed(Start.AddMinutes(15)));

        Assert.Equal(1m, candle.Open);
        Assert.Equal(4m, candle.High);
        Assert.Equal(1m, candle.Low);
        Assert.Equal(3m, candle.Close);
        Assert.False(aggregator.Add(Price(Start.AddMinutes(9), 2m)));
        Assert.Empty(aggregator.DrainClosed(Start.AddMinutes(30)));
    }

    [Fact]
    public void Aggregator_keeps_distinct_prices_with_the_same_second()
    {
        var aggregator = new TwelveDataCandleAggregator();
        aggregator.Add(Price(Start.AddSeconds(2), 2m));
        aggregator.Add(Price(Start.AddSeconds(2), 5m));
        Assert.False(aggregator.Add(Price(Start.AddSeconds(2), 5m)));
        aggregator.Add(Price(Start.AddSeconds(1), 3m));
        aggregator.Add(Price(Start.AddSeconds(1), 4m));

        var candle = Assert.Single(aggregator.DrainClosed(Start.AddMinutes(15)));

        Assert.Equal(3m, candle.Open);
        Assert.Equal(5m, candle.Close);
        Assert.Equal(5m, candle.High);
        Assert.Equal(2m, candle.Low);
    }

    [Fact]
    public void Aggregator_routes_restart_mid_window_to_rest_instead_of_persisting_partial_candle()
    {
        var aggregator = new TwelveDataCandleAggregator();
        aggregator.StartSession(Start.AddMinutes(7), ["EUR-USD"]);
        aggregator.Add(Price(Start.AddMinutes(8), 2m));
        aggregator.Add(Price(Start.AddMinutes(14), 3m));

        var drained = aggregator.DrainClosedWithCompleteness(Start.AddMinutes(15));

        Assert.Empty(drained.Candles);
        var gap = Assert.Single(drained.RecoveryWindows);
        Assert.Equal("EUR-USD", gap.Symbol);
        Assert.Equal(Start, gap.WindowStart);
        Assert.Equal(Start.AddMinutes(15), gap.WindowEnd);
    }

    [Fact]
    public void Aggregator_uses_subscription_ack_not_socket_connect_for_completeness()
    {
        var aggregator = new TwelveDataCandleAggregator();
        aggregator.BeginSession(Start, ["EUR-USD"]);
        aggregator.ActivateSession(Start.AddSeconds(2));
        aggregator.Add(Price(Start.AddSeconds(3), 2m));

        var drained = aggregator.DrainClosedWithCompleteness(Start.AddMinutes(15));

        Assert.Empty(drained.Candles);
        Assert.Single(drained.RecoveryWindows);
    }

    [Fact]
    public void Aggregator_taints_disconnect_window_but_accepts_next_continuous_window_after_reconnect()
    {
        var aggregator = new TwelveDataCandleAggregator();
        aggregator.StartSession(Start, ["EUR-USD"]);
        aggregator.Add(Price(Start.AddMinutes(2), 1m));
        aggregator.EndSession(Start.AddMinutes(7));
        aggregator.StartSession(Start.AddMinutes(8), ["EUR-USD"]);
        aggregator.Add(Price(Start.AddMinutes(10), 2m));

        var interrupted = aggregator.DrainClosedWithCompleteness(Start.AddMinutes(15));
        Assert.Empty(interrupted.Candles);
        Assert.Single(interrupted.RecoveryWindows);

        for (var minute = 15; minute < 30; minute++)
            aggregator.Add(Price(Start.AddMinutes(minute), minute == 15 ? 3m : 4m));
        var continuous = aggregator.DrainClosedWithCompleteness(Start.AddMinutes(30));
        Assert.Empty(continuous.RecoveryWindows);
        var candle = Assert.Single(continuous.Candles);
        Assert.Equal(3m, candle.Open);
        Assert.Equal(4m, candle.Close);
    }

    [Fact]
    public void Aggregator_marks_missing_symbol_window_for_recovery_even_without_ticks()
    {
        var aggregator = new TwelveDataCandleAggregator();
        aggregator.StartSession(Start, ["EUR-USD", "XAU-USD"]);
        for (var minute = 0; minute < 15; minute++)
            aggregator.Add(Price(Start.AddMinutes(minute), 1m));

        var drained = aggregator.DrainClosedWithCompleteness(Start.AddMinutes(15));

        Assert.Single(drained.Candles);
        Assert.Equal("XAU-USD", Assert.Single(drained.RecoveryWindows).Symbol);
    }

    [Fact]
    public void Aggregator_routes_a_symbol_that_goes_silent_mid_window_to_rest()
    {
        var aggregator = new TwelveDataCandleAggregator();
        aggregator.StartSession(Start, ["EUR-USD"]);
        aggregator.Add(Price(Start, 1m));

        var drained = aggregator.DrainClosedWithCompleteness(Start.AddMinutes(15));

        Assert.Empty(drained.Candles);
        var recovery = Assert.Single(drained.RecoveryWindows);
        Assert.Equal("EUR-USD", recovery.Symbol);
        Assert.Equal(Start, recovery.WindowStart);
    }

    [Fact]
    public void Live_store_returns_first_tick_in_period_and_latest_does_not_regress()
    {
        var store = new TwelveDataLiveQuoteStore();
        store.Record(Price(Start.AddSeconds(4), 4m));
        store.Record(Price(Start.AddSeconds(1), 1m));
        store.Record(Price(Start.AddSeconds(-1), 9m));

        Assert.True(store.TryGetAtOrAfter("EUR-USD", Start, Start.AddMinutes(1), out var first));
        Assert.Equal(Start.AddSeconds(1), first.Timestamp);
        Assert.Equal(1m, first.Price);
        Assert.True(store.TryGetLatest("EUR-USD", out var latest));
        Assert.Equal(Start.AddSeconds(4), latest.Timestamp);
        Assert.False(store.Record(Price(Start.AddSeconds(1), 99m)));
        Assert.True(store.TryGetAtOrAfter("EUR-USD", Start, Start.AddMinutes(1), out first));
        Assert.Equal(1m, first.Price);
    }

    [Fact]
    public void Subscription_state_preserves_partial_success_and_fails_omissions_closed()
    {
        var state = new TwelveDataSubscriptionState();
        state.BeginConnection(["EUR-USD", "XAU-USD"]);

        state.Apply(new TwelveDataSubscribeStatusEvent("warning",
            [new TwelveDataSubscriptionSuccess("EUR-USD", "EUR/USD")],
            []),
            Start);
        var snapshot = state.Snapshot();

        Assert.True(snapshot.Connected);
        Assert.Equal(["EUR-USD"], snapshot.ActiveSymbols);
        Assert.Equal(["XAU-USD"], snapshot.FailedSymbols);
        Assert.Empty(snapshot.PendingSymbols);
        Assert.True(snapshot.HasContinuousCoverage("EUR-USD", Start));
        Assert.False(snapshot.HasContinuousCoverage("EUR-USD", Start.AddTicks(-1)));
        state.MarkDisconnected();
        snapshot = state.Snapshot();
        Assert.False(snapshot.Connected);
        Assert.Empty(snapshot.ActiveSymbols);
        Assert.Equal(2, snapshot.FailedSymbols.Count);
    }

    [Fact]
    public void Live_quote_pipeline_rejects_legacy_symbols()
    {
        Assert.Throws<ArgumentException>(() =>
            new TwelveDataSubscriptionState().BeginConnection(["GBP-USD"]));
        Assert.Throws<ArgumentException>(() =>
            new TwelveDataCandleAggregator().BeginSession(Start, ["GBP-USD"]));
        Assert.Throws<ArgumentException>(() => new TwelveDataLiveQuoteStore().Record(
            Price(Start, 1m) with { Symbol = "GBP-USD", ProviderSymbol = "GBP/USD" }));
    }

    [Fact]
    public void Recovery_selects_only_failed_subscriptions_but_all_symbols_after_disconnect()
    {
        var desired = new[] { "EUR-USD", "XAU-USD" };
        var connected = new TwelveDataSubscriptionSnapshot(true,
            new HashSet<string>(["EUR-USD"]), new HashSet<string>(["XAU-USD"]),
            new HashSet<string>());

        Assert.Equal(["XAU-USD"], TwelveDataRecoveryPlanner.SelectSymbols(desired, connected));
        Assert.Equal(desired.Order(), TwelveDataRecoveryPlanner.SelectSymbols(desired,
            connected with { Connected = false }).Order());
        Assert.Equal(desired.Order(), TwelveDataRecoveryPlanner.SelectClosedGapSymbols(desired).Order());
    }

    [Fact]
    public void Incomplete_recovery_window_selection_advances_and_wraps()
    {
        var first = Start;
        var later = Start.AddHours(1);

        Assert.Equal(first, TwelveDataRecoveryPlanner.SelectNextWindow([first, later], null));
        Assert.Equal(later, TwelveDataRecoveryPlanner.SelectNextWindow([first, later], first));
        Assert.Equal(first, TwelveDataRecoveryPlanner.SelectNextWindow([first, later], later));
    }

    [Fact]
    public void Incomplete_valid_empty_or_single_bar_stops_retry_while_error_stays_queued()
    {
        var pending = new HashSet<TwelveDataCandleRecoveryWindow>
        {
            new("EUR-USD", Start, Start.AddMinutes(15)),
            new("XAU-USD", Start, Start.AddMinutes(15)),
            new("WTI-USD", Start, Start.AddMinutes(15))
        };
        var result = AvailableResult(
            new Dictionary<string, IReadOnlyList<TwelveDataBar>>(StringComparer.Ordinal)
            {
                ["EUR-USD"] = Array.Empty<TwelveDataBar>(),
                ["XAU-USD"] = [Bar("XAU-USD", Start)]
            },
            new Dictionary<string, string>(StringComparer.Ordinal) { ["WTI-USD"] = "provider error" });

        var confirmed = TwelveDataRecoveryPlanner.ConfirmIncompleteWindow(
            pending, result, Start, Start.AddMinutes(15));

        Assert.Equal(["EUR-USD", "XAU-USD"], confirmed.Order());
        Assert.Equal("WTI-USD", Assert.Single(pending).Symbol);
    }

    [Fact]
    public void Historical_valid_empty_or_sparse_session_is_bounded_and_errors_remain_unconfirmed()
    {
        var store = new TwelveDataHistoricalSessionConfirmations(2);
        var closedEnd = Start.AddHours(2);
        var result = AvailableResult(
            new Dictionary<string, IReadOnlyList<TwelveDataBar>>(StringComparer.Ordinal)
            {
                ["EUR-USD"] = Array.Empty<TwelveDataBar>(),
                ["XAU-USD"] = [Bar("XAU-USD", Start.AddHours(1))]
            },
            new Dictionary<string, string>(StringComparer.Ordinal) { ["WTI-USD"] = "provider error" });

        store.ConfirmAvailable(result, Start.AddHours(1), Start.AddHours(2), closedEnd);

        Assert.True(store.IsConfirmed("EUR-USD", Start.AddHours(1)));
        Assert.True(store.IsConfirmed("XAU-USD", Start.AddHours(1)));
        Assert.False(store.IsConfirmed("WTI-USD", Start.AddHours(1)));
        Assert.Equal(2, store.Count);

        store.Prune(Start.AddHours(4));
        Assert.Equal(0, store.Count);
        Assert.False(new TwelveDataHistoricalSessionConfirmations(2)
            .IsConfirmed("EUR-USD", Start.AddHours(1)));
    }

    [Fact]
    public void Rest_recovery_yields_credits_through_each_exact_fifteen_minute_creation_grace()
    {
        var grace = TimeSpan.FromMinutes(3);

        foreach (var minute in new[] { 0, 15, 30, 45 })
        {
            var boundary = Start.AddMinutes(minute);
            Assert.True(TwelveDataRecoveryPlanner.IsProvisioningGrace(boundary, grace));
            Assert.True(TwelveDataRecoveryPlanner.IsProvisioningGrace(boundary.Add(grace).AddTicks(-1), grace));
            Assert.False(TwelveDataRecoveryPlanner.IsProvisioningGrace(boundary.Add(grace), grace));
        }
        Assert.False(TwelveDataRecoveryPlanner.IsProvisioningGrace(Start.AddMinutes(59), grace));
        Assert.False(TwelveDataRecoveryPlanner.CanRunBackgroundRecovery(
            provisioningGrace: true, pendingForexResolution: false));
        Assert.False(TwelveDataRecoveryPlanner.CanRunBackgroundRecovery(
            provisioningGrace: false, pendingForexResolution: true));
        Assert.True(TwelveDataRecoveryPlanner.CanRunBackgroundRecovery(
            provisioningGrace: false, pendingForexResolution: false));
    }

    [Fact]
    public void WebSocket_actions_use_official_subscribe_and_heartbeat_payloads()
    {
        Assert.Equal("{\"action\":\"subscribe\",\"params\":{\"symbols\":\"EUR/USD,XAU/USD\"}}",
            TwelveDataWebSocketActions.Subscribe(["EUR-USD", "XAU-USD"]));
        Assert.Equal("{\"action\":\"heartbeat\"}", TwelveDataWebSocketActions.Heartbeat());
    }

    [Fact]
    public void Reconnect_backoff_is_bounded_and_resets_after_a_healthy_session()
    {
        var backoff = new TwelveDataReconnectBackoff(TimeSpan.FromSeconds(4));

        Assert.Equal(TimeSpan.FromSeconds(1), backoff.NextDelay());
        Assert.Equal(TimeSpan.FromSeconds(2), backoff.NextDelay());
        Assert.Equal(TimeSpan.FromSeconds(4), backoff.NextDelay());
        Assert.Equal(TimeSpan.FromSeconds(4), backoff.NextDelay());
        backoff.Reset();
        Assert.Equal(TimeSpan.FromSeconds(1), backoff.NextDelay());
    }

    [Fact]
    public void Historical_recovery_cursor_is_newest_first_fair_and_wraps()
    {
        var cursor = new TwelveDataRecoveryCursor(3);

        Assert.Equal(1, cursor.NextOffset()); // failed/empty weekend hour still advances
        Assert.Equal(2, cursor.NextOffset());
        Assert.Equal(3, cursor.NextOffset());
        Assert.Equal(1, cursor.NextOffset());
        Assert.Equal(2, cursor.NextOffset());
    }

    [Fact]
    public void Historical_recovery_cursor_restart_begins_from_newest_hour()
    {
        var previousProcess = new TwelveDataRecoveryCursor(3);
        _ = previousProcess.NextOffset();
        _ = previousProcess.NextOffset();

        var restartedProcess = new TwelveDataRecoveryCursor(3);

        Assert.Equal(1, restartedProcess.NextOffset());
    }

    [Theory]
    [InlineData("1h", 2028, 2, 1, 12, 0, 2028, 2, 1, 13, 0)]
    [InlineData("4h", 2028, 2, 1, 12, 0, 2028, 2, 1, 16, 0)]
    [InlineData("1d", 2028, 2, 1, 0, 0, 2028, 2, 2, 0, 0)]
    [InlineData("1mo", 2028, 2, 1, 0, 0, 2028, 3, 1, 0, 0)]
    public void Rollups_use_exact_utc_boundaries_including_leap_month(string interval,
        int year, int month, int day, int hour, int minute,
        int endYear, int endMonth, int endDay, int endHour, int endMinute)
    {
        var target = new DateTimeOffset(year, month, day, hour, minute, 0, TimeSpan.Zero);
        var targetEnd = new DateTimeOffset(endYear, endMonth, endDay, endHour, endMinute, 0, TimeSpan.Zero);
        var count = checked((int)((targetEnd - target).Ticks / TimeSpan.FromMinutes(15).Ticks));
        var inputs = Enumerable.Range(0, count)
            .Select(index => Candle(target.AddMinutes(index * 15),
                index == 0 ? 1m : 2m,
                index == count - 1 ? 5m : 3m,
                index == 0 ? 0.5m : 1.5m,
                index == count - 1 ? 4m : 2m,
                index == 0 ? 10m : index == count - 1 ? 20m : 0m))
            .ToArray();

        var result = Assert.IsType<QuoteCandle>(QuoteCandleRollup.Build(interval, target, inputs, targetEnd));

        Assert.Equal(target, result.WindowStart);
        Assert.Equal(targetEnd, result.WindowEnd);
        Assert.Equal(1m, result.Open);
        Assert.Equal(5m, result.High);
        Assert.Equal(0.5m, result.Low);
        Assert.Equal(4m, result.Close);
        Assert.Equal(30m, result.Volume);
        Assert.Equal("derived-15m", result.Source);
    }

    [Fact]
    public void Rollup_rejects_partial_or_gapped_inputs()
    {
        var complete = Enumerable.Range(0, 4)
            .Select(index => Candle(Start.AddMinutes(index * 15), 1m, 2m, 0.5m, 1.5m, null))
            .ToArray();

        Assert.NotNull(QuoteCandleRollup.Build("1h", Start, complete, Start.AddHours(1)));
        Assert.Null(QuoteCandleRollup.Build("1h", Start, complete.Take(3), Start.AddHours(1)));
        Assert.Null(QuoteCandleRollup.Build("1h", Start, complete.Where((_, index) => index != 1), Start.AddHours(1)));
    }

    [Fact]
    public async Task Persistence_is_restart_idempotent_and_never_rewrites_existing_candle()
    {
        var options = new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var first = new PredictionMarketDbContext(options);
        var original = Candle(Start, 1m, 2m, 0.5m, 1.5m, null);

        Assert.Equal(1, await QuoteCandlePersistence.PersistAsync(first, [original, original]));
        first.ChangeTracker.Clear();
        var replacement = Candle(Start, 9m, 10m, 8m, 9.5m, null);
        Assert.Equal(0, await QuoteCandlePersistence.PersistAsync(first, [replacement]));

        await using var restarted = new PredictionMarketDbContext(options);
        var persisted = Assert.Single(await restarted.QuoteCandles.AsNoTracking().ToListAsync());
        Assert.Equal(1m, persisted.Open);
        Assert.Equal(1.5m, persisted.Close);
    }

    [Fact]
    public async Task PostgreSql_persistence_batches_large_ranges_and_keeps_transaction_semantics()
    {
        if (ConfiguredConnectionString is null) return;
        await using var database = await QuoteCandleDatabase.CreateAsync();
        await using (var migrate = database.CreateDbContext())
            await migrate.Database.MigrateAsync();

        var candles = Enumerable.Range(0, 1_201)
            .Select(index => Candle(Start.AddMinutes(index * 15), 1m, 2m, 0.5m, 1.5m,
                index % 2 == 0 ? null : index))
            .ToArray();

        await using (var rolledBack = database.CreateDbContext())
        {
            await using var transaction = await rolledBack.Database.BeginTransactionAsync();
            Assert.Equal(candles.Length, await QuoteCandlePersistence.PersistAsync(rolledBack, candles));
            Assert.Equal(candles.Length, await rolledBack.QuoteCandles.CountAsync());
            await transaction.RollbackAsync();
        }

        await using (var persisted = database.CreateDbContext())
        {
            Assert.Empty(await persisted.QuoteCandles.AsNoTracking().ToListAsync());
            Assert.Equal(candles.Length, await QuoteCandlePersistence.PersistAsync(persisted, candles));
            Assert.Equal(0, await QuoteCandlePersistence.PersistAsync(persisted, candles));
            Assert.Equal(candles.Length, await persisted.QuoteCandles.CountAsync());
            Assert.Null((await persisted.QuoteCandles.AsNoTracking()
                .SingleAsync(x => x.WindowStart == Start)).Volume);
            Assert.Equal(1m, (await persisted.QuoteCandles.AsNoTracking()
                .SingleAsync(x => x.WindowStart == Start.AddMinutes(15))).Volume);
        }
    }

    private static TwelveDataPriceEvent Price(DateTimeOffset timestamp, decimal price) =>
        new("EUR-USD", "EUR/USD", timestamp, price, null, null, null,
            "Forex", "FOREX", "Forex", "USD", "EUR", "USD");

    private static TwelveDataBar Bar(string symbol, DateTimeOffset start) =>
        new(symbol, start, start.AddMinutes(15), 1m, 2m, 0.5m, 1.5m, null);

    private static TwelveDataTimeSeriesResult AvailableResult(
        IReadOnlyDictionary<string, IReadOnlyList<TwelveDataBar>> series,
        IReadOnlyDictionary<string, string> errors) => new(series, errors);

    private static QuoteCandle Candle(DateTimeOffset start, decimal open, decimal high, decimal low, decimal close,
        decimal? volume) => QuoteCandle.Create("twelvedata", "EUR-USD", "15m", start, start.AddMinutes(15),
        open, high, low, close, volume, "rest", start.AddMinutes(16));

    private static string? ConfiguredConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
        ?? Environment.GetEnvironmentVariable("ConnectionStrings:Postgres");

    private sealed class QuoteCandleDatabase(
        string adminConnectionString,
        string connectionString,
        string databaseName) : IAsyncDisposable
    {
        private const string Prefix = "prediction_market_quote_batch_";

        public static async Task<QuoteCandleDatabase> CreateAsync()
        {
            var databaseName = $"{Prefix}{Guid.NewGuid():N}";
            var admin = new NpgsqlConnectionStringBuilder(ConfiguredConnectionString)
                { Database = "postgres", Pooling = false };
            var test = new NpgsqlConnectionStringBuilder(ConfiguredConnectionString)
                { Database = databaseName, Pooling = false };
            await using var connection = new NpgsqlConnection(admin.ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{databaseName}\"", connection);
            await command.ExecuteNonQueryAsync();
            return new QuoteCandleDatabase(admin.ConnectionString, test.ConnectionString, databaseName);
        }

        public PredictionMarketDbContext CreateDbContext() => new(
            new DbContextOptionsBuilder<PredictionMarketDbContext>().UseNpgsql(connectionString).Options);

        public async ValueTask DisposeAsync()
        {
            if (!databaseName.StartsWith(Prefix, StringComparison.Ordinal) ||
                !Guid.TryParseExact(databaseName[Prefix.Length..], "N", out _)) return;
            NpgsqlConnection.ClearAllPools();
            await using var connection = new NpgsqlConnection(adminConnectionString);
            await connection.OpenAsync();
            await using (var terminate = new NpgsqlCommand(
                "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = @database AND pid <> pg_backend_pid()",
                connection))
            {
                terminate.Parameters.AddWithValue("database", databaseName);
                await terminate.ExecuteNonQueryAsync();
            }
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{databaseName}\"", connection);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
