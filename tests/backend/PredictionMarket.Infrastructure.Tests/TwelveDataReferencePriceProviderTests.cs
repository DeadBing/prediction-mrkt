using System.Net;
using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Npgsql;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class TwelveDataReferencePriceProviderTests
{
    private const string Secret = "testkey12345678";
    private static readonly DateTimeOffset Start = new(2026, 8, 13, 12, 0, 0, TimeSpan.Zero);

    public static TheoryData<DateTimeOffset, DateTimeOffset> ExactPeriodWindows => new()
    {
        { Start, Start.AddHours(1) },
        { new DateTimeOffset(2026, 8, 13, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 8, 14, 0, 0, 0, TimeSpan.Zero) },
        { new DateTimeOffset(2026, 8, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero) },
        { new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero) }
    };

    public static TheoryData<string> UnavailableFinalResponses => new()
    {
        { "{\"status\":\"error\",\"message\":\"not available\"}" },
        { "{\"meta\":{\"symbol\":\"EUR/USD\",\"interval\":\"15min\",\"timezone\":\"UTC\"},\"values\":[],\"status\":\"ok\"}" }
    };

    [Theory]
    [MemberData(nameof(ExactPeriodWindows))]
    public void Aggregate_supports_every_market_period_from_contiguous_15m_bars(
        DateTimeOffset start, DateTimeOffset end)
    {
        var count = checked((int)((end - start).TotalMinutes / 15));
        var bars = Enumerable.Range(0, count).Select(index => new TwelveDataBar(
            "EUR-USD",
            start.AddMinutes(15 * index),
            start.AddMinutes(15 * (index + 1)),
            100m + index,
            102m + index,
            99m + index,
            101m + index,
            1m)).ToArray();

        var aggregate = TwelveDataReferencePriceProvider.Aggregate(
            "EUR-USD", start, end, bars);

        Assert.Equal(start, aggregate.WindowStart);
        Assert.Equal(end, aggregate.WindowEnd);
        Assert.Equal(100m, aggregate.Open);
        Assert.Equal(100m + count, aggregate.Close);
        Assert.Equal(99m, aggregate.Low);
        Assert.Equal(101m + count, aggregate.High);
        Assert.Equal(count, aggregate.Volume);
    }

    [Fact]
    public async Task Final_requires_two_stable_rest_observations_and_keeps_evidence_key_free()
    {
        await using var db = CreateDb();
        SeedHour(db);
        await db.SaveChangesAsync();
        var handler = new RecordingHandler(_ => JsonHour());
        var clock = new MutableTimeProvider(Start.AddHours(2));
        var provider = CreateProvider(db, handler, clock);

        var first = await provider.FetchFinalAsync("EUR-USD", "1h", Start, Start.AddHours(1));
        var beforeDelay = await provider.FetchFinalAsync("EUR-USD", "1h", Start, Start.AddHours(1));

        Assert.False(first.IsAvailable);
        Assert.False(beforeDelay.IsAvailable);
        Assert.Equal(1, await db.TwelveDataRestObservations.CountAsync());
        Assert.Equal(1, handler.RequestCount);

        clock.Advance(TimeSpan.FromSeconds(3));
        var result = await provider.FetchFinalAsync("EUR-USD", "1h", Start, Start.AddHours(1));

        Assert.True(result.IsAvailable);
        Assert.Equal(100m, result.Candle!.Open);
        Assert.Equal(104m, result.Candle.Close);
        Assert.Equal(99m, result.Candle.Low);
        Assert.Equal(105m, result.Candle.High);
        Assert.False(string.IsNullOrWhiteSpace(result.Candle.SourceUrl));
        Assert.False(string.IsNullOrWhiteSpace(result.Candle.VerificationSourceUrl));
        Assert.NotEqual(result.Candle.SourceUrl, result.Candle.VerificationSourceUrl);
        Assert.DoesNotContain(Secret, result.Candle.SourceUrl!, StringComparison.Ordinal);
        Assert.DoesNotContain("apikey", result.Candle.SourceUrl!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Secret, result.Candle.VerificationSourceUrl!, StringComparison.Ordinal);
        Assert.DoesNotContain("apikey", result.Candle.VerificationSourceUrl!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("apikey", handler.Authorization?.Scheme);
        Assert.Equal(Secret, handler.Authorization?.Parameter);
        Assert.DoesNotContain("apikey", handler.RequestUri!.Query, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, handler.RequestCount);
    }

    [Theory]
    [InlineData("GBP-USD", "GBP/USD")]
    [InlineData("AUD-USD", "AUD/USD")]
    [InlineData("USD-JPY", "USD/JPY")]
    [InlineData("XAG-USD", "XAG/USD")]
    [InlineData("WTI-USD", "WTI/USD")]
    [InlineData("XBR-USD", "XBR/USD")]
    public async Task Final_resolution_remains_available_for_existing_legacy_markets(
        string symbol, string providerSymbol)
    {
        await using var db = CreateDb();
        db.QuoteCandles.Add(QuoteCandle.Create("twelvedata", symbol, "15m",
            Start, Start.AddMinutes(15), 100m, 102m, 99m, 101m, null,
            "websocket", Start.AddHours(1).AddMinutes(1)));
        await db.SaveChangesAsync();
        var json = $"{{\"meta\":{{\"symbol\":\"{providerSymbol}\",\"interval\":\"15min\",\"timezone\":\"UTC\"}}," +
                   "\"values\":[{\"datetime\":\"2026-08-13 12:00:00\",\"open\":\"100\",\"high\":\"102\",\"low\":\"99\",\"close\":\"101\"}],\"status\":\"ok\"}";
        var handler = new RecordingHandler(_ => json);
        var clock = new MutableTimeProvider(Start.AddHours(2));
        var provider = CreateProvider(db, handler, clock);

        var first = await provider.FetchFinalAsync(symbol, "1h", Start, Start.AddHours(1));
        clock.Advance(TimeSpan.FromSeconds(3));
        var result = await provider.FetchFinalAsync(symbol, "1h", Start, Start.AddHours(1));

        Assert.False(first.IsAvailable);
        Assert.True(result.IsAvailable);
        Assert.Equal(symbol, result.Candle!.Symbol);
        Assert.Equal(101m, result.Candle.Close);
        Assert.Contains(Uri.EscapeDataString(providerSymbol), handler.RequestUri!.Query,
            StringComparison.Ordinal);
        Assert.Equal(2, handler.RequestCount);
    }

    [Theory]
    [MemberData(nameof(UnavailableFinalResponses))]
    public async Task Final_does_not_persist_an_observation_for_error_or_empty_rest_series(string response)
    {
        await using var db = CreateDb();
        SeedHour(db);
        await db.SaveChangesAsync();
        var handler = new RecordingHandler(_ => response);
        var provider = CreateProvider(db, handler);

        var result = await provider.FetchFinalAsync("EUR-USD", "1h", Start, Start.AddHours(1));

        Assert.False(result.IsAvailable);
        Assert.Empty(await db.TwelveDataRestObservations.AsNoTracking().ToListAsync());
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task Final_is_retryable_when_rest_cannot_confirm_the_sparse_stored_series()
    {
        await using var db = CreateDb();
        SeedHour(db, skipIndex: 2);
        await db.SaveChangesAsync();
        var handler = new RecordingHandler(_ => "{\"status\":\"error\",\"message\":\"not available\"}");
        var provider = CreateProvider(db, handler);

        var result = await provider.FetchFinalAsync("EUR-USD", "1h", Start, Start.AddHours(1));

        Assert.False(result.IsAvailable);
        Assert.Contains("stability observation is unavailable", result.RetryableError!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Stable_rest_confirmation_persists_missing_quote_history_without_overwriting_existing_rows()
    {
        await using var db = CreateDb();
        SeedHour(db, skipIndex: 2);
        await db.SaveChangesAsync();
        var handler = new RecordingHandler(_ => JsonHour());
        var clock = new MutableTimeProvider(Start.AddHours(2));
        var provider = CreateProvider(db, handler, clock);

        var first = await provider.FetchFinalAsync("EUR-USD", "1h", Start, Start.AddHours(1));

        Assert.False(first.IsAvailable);
        Assert.Contains("first", first.RetryableError!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(3, await db.QuoteCandles.CountAsync(candle => candle.Interval == "15m"));
        Assert.Equal(1, await db.TwelveDataRestObservations.CountAsync());

        clock.Advance(TimeSpan.FromSeconds(3));
        var verified = await provider.FetchFinalAsync("EUR-USD", "1h", Start, Start.AddHours(1));

        Assert.True(verified.IsAvailable);
        Assert.Equal(104m, verified.Candle!.Close);
        Assert.Equal(4, await db.QuoteCandles.CountAsync(candle => candle.Interval == "15m"));
        Assert.Equal(1, await db.QuoteCandles.CountAsync(candle => candle.Interval == "1h"));
        Assert.Equal(2, await db.TwelveDataRestObservations.CountAsync());
    }

    [Fact]
    public async Task Final_uses_stable_rest_ohlc_when_immutable_websocket_bars_differ()
    {
        await using var db = CreateDb();
        SeedHour(db);
        await db.SaveChangesAsync();
        var original = await db.QuoteCandles.AsNoTracking()
            .Where(candle => candle.Interval == "15m")
            .OrderBy(candle => candle.WindowStart)
            .Select(candle => new
            {
                candle.Id, candle.WindowStart, candle.WindowEnd, candle.Open, candle.High,
                candle.Low, candle.Close, candle.Volume, candle.Source, candle.RetrievedAt
            })
            .ToListAsync();
        var handler = new RecordingHandler(_ => JsonHour(finalClose: 103.5m));
        var clock = new MutableTimeProvider(Start.AddHours(2));
        var provider = CreateProvider(db, handler, clock);

        var first = await provider.FetchFinalAsync("EUR-USD", "1h", Start, Start.AddHours(1));
        clock.Advance(TimeSpan.FromSeconds(3));
        var result = await provider.FetchFinalAsync("EUR-USD", "1h", Start, Start.AddHours(1));

        Assert.False(first.IsAvailable);
        Assert.True(result.IsAvailable);
        Assert.Equal(103.5m, result.Candle!.Close);
        Assert.Equal(105m, result.Candle.High);

        var persisted = await db.QuoteCandles.AsNoTracking()
            .Where(candle => candle.Interval == "15m")
            .OrderBy(candle => candle.WindowStart)
            .Select(candle => new
            {
                candle.Id, candle.WindowStart, candle.WindowEnd, candle.Open, candle.High,
                candle.Low, candle.Close, candle.Volume, candle.Source, candle.RetrievedAt
            })
            .ToListAsync();
        Assert.Equal(original, persisted);
        Assert.All(persisted, candle => Assert.Equal("websocket", candle.Source));
    }

    [Fact]
    public async Task Final_uses_last_available_session_close_across_weekend_or_holiday_gaps()
    {
        var dayStart = new DateTimeOffset(2026, 8, 13, 0, 0, 0, TimeSpan.Zero);
        var end = dayStart.AddDays(1);
        await using var db = CreateDb();
        db.QuoteCandles.AddRange(
            QuoteCandle.Create("twelvedata", "EUR-USD", "15m", dayStart, dayStart.AddMinutes(15),
                1.10m, 1.12m, 1.09m, 1.11m, null, "websocket", end.AddMinutes(1)),
            QuoteCandle.Create("twelvedata", "EUR-USD", "15m", dayStart.AddHours(20).AddMinutes(45),
                dayStart.AddHours(21), 1.20m, 1.23m, 1.19m, 1.22m, null, "websocket", end.AddMinutes(1)));
        await db.SaveChangesAsync();
        var handler = new RecordingHandler(_ => JsonSparse(
            (dayStart, 1.10m, 1.12m, 1.09m, 1.11m),
            (dayStart.AddHours(20).AddMinutes(45), 1.20m, 1.23m, 1.19m, 1.22m)));
        var clock = new MutableTimeProvider(end.AddMinutes(3));
        var provider = CreateProvider(db, handler, clock);

        var first = await provider.FetchFinalAsync("EUR-USD", "1d", dayStart, end);
        clock.Advance(TimeSpan.FromSeconds(3));
        var result = await provider.FetchFinalAsync("EUR-USD", "1d", dayStart, end);

        Assert.False(first.IsAvailable);
        Assert.True(result.IsAvailable);
        Assert.Equal(dayStart, result.Candle!.WindowStart);
        Assert.Equal(end, result.Candle.WindowEnd);
        Assert.Equal(1.10m, result.Candle.Open);
        Assert.Equal(1.22m, result.Candle.Close);
        Assert.Equal(1.23m, result.Candle.High);
        Assert.Equal(1.09m, result.Candle.Low);
        var daily = await db.QuoteCandles.AsNoTracking().SingleAsync(candle => candle.Interval == "1d");
        Assert.Equal("verified-session-15m", daily.Source);
        Assert.Equal(1.10m, daily.Open);
        Assert.Equal(1.22m, daily.Close);
        Assert.Null(daily.Volume);
    }

    [Fact]
    public async Task Final_restarts_stability_when_rest_snapshot_changes_then_accepts_the_repeated_snapshot()
    {
        await using var db = CreateDb();
        SeedHour(db);
        await db.SaveChangesAsync();
        var request = 0;
        var handler = new RecordingHandler(_ => request++ == 0
            ? JsonHour(finalClose: 103.5m)
            : JsonHour(finalClose: 103.25m));
        var clock = new MutableTimeProvider(Start.AddHours(3));
        var provider = CreateProvider(db, handler, clock);

        var firstA = await provider.FetchFinalAsync("EUR-USD", "1h", Start, Start.AddHours(1));
        clock.Advance(TimeSpan.FromSeconds(3));
        var changedB = await provider.FetchFinalAsync("EUR-USD", "1h", Start, Start.AddHours(1));
        clock.Advance(TimeSpan.FromSeconds(3));
        var repeatedB = await provider.FetchFinalAsync("EUR-USD", "1h", Start, Start.AddHours(1));

        Assert.False(firstA.IsAvailable);
        Assert.False(changedB.IsAvailable);
        Assert.True(repeatedB.IsAvailable);
        Assert.Equal(103.25m, repeatedB.Candle!.Close);
        Assert.Equal(3, handler.RequestCount);
        Assert.Equal(2, await db.TwelveDataRestObservations.CountAsync());
    }

    [Fact]
    public async Task Final_does_not_reuse_a_nonconsecutive_matching_observation_after_a_b_a()
    {
        await using var db = CreateDb();
        SeedHour(db);
        await db.SaveChangesAsync();
        var request = 0;
        var handler = new RecordingHandler(_ => request++ switch
        {
            0 => JsonHour(finalClose: 103.5m),
            1 => JsonHour(finalClose: 103.25m),
            _ => JsonHour(finalClose: 103.5m)
        });
        var clock = new MutableTimeProvider(Start.AddHours(3));
        var provider = CreateProvider(db, handler, clock);

        Assert.False((await provider.FetchFinalAsync(
            "EUR-USD", "1h", Start, Start.AddHours(1))).IsAvailable);
        clock.Advance(TimeSpan.FromSeconds(3));
        Assert.False((await provider.FetchFinalAsync(
            "EUR-USD", "1h", Start, Start.AddHours(1))).IsAvailable);
        clock.Advance(TimeSpan.FromSeconds(3));
        Assert.False((await provider.FetchFinalAsync(
            "EUR-USD", "1h", Start, Start.AddHours(1))).IsAvailable);

        var immediate = await provider.FetchFinalAsync("EUR-USD", "1h", Start, Start.AddHours(1));

        Assert.False(immediate.IsAvailable);
        Assert.Contains("stability delay", immediate.RetryableError!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(3, handler.RequestCount);
    }

    [Fact]
    public async Task Final_fingerprint_detects_changed_timestamp_set_even_when_aggregate_ohlc_is_equal()
    {
        await using var db = CreateDb();
        SeedHour(db);
        await db.SaveChangesAsync();
        var request = 0;
        var handler = new RecordingHandler(_ => request++ == 0
            ? JsonSparse((Start, 1m, 2m, 0.5m, 1.5m))
            : JsonSparse((Start.AddMinutes(15), 1m, 2m, 0.5m, 1.5m)));
        var clock = new MutableTimeProvider(Start.AddHours(3));
        var provider = CreateProvider(db, handler, clock);

        var firstA = await provider.FetchFinalAsync("EUR-USD", "1h", Start, Start.AddHours(1));
        clock.Advance(TimeSpan.FromSeconds(3));
        var changedB = await provider.FetchFinalAsync("EUR-USD", "1h", Start, Start.AddHours(1));
        clock.Advance(TimeSpan.FromSeconds(3));
        var repeatedB = await provider.FetchFinalAsync("EUR-USD", "1h", Start, Start.AddHours(1));

        Assert.False(firstA.IsAvailable);
        Assert.False(changedB.IsAvailable);
        Assert.True(repeatedB.IsAvailable);
        Assert.Equal(1.5m, repeatedB.Candle!.Close);
        var fingerprints = await db.TwelveDataRestObservations.AsNoTracking()
            .OrderBy(observation => observation.ObservedAt)
            .ThenBy(observation => observation.Id)
            .Select(observation => observation.SeriesFingerprint)
            .ToListAsync();
        Assert.Equal(2, fingerprints.Count);
        Assert.Equal(fingerprints[0], fingerprints[1]);
    }

    [Fact]
    public async Task Final_rest_observation_survives_a_new_dbcontext_and_provider()
    {
        var databaseName = $"twelve-provider-restart-{Guid.NewGuid():N}";
        var root = new InMemoryDatabaseRoot();
        var dbOptions = new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase(databaseName, root).Options;
        var handler = new RecordingHandler(_ => JsonHour(finalClose: 103.5m));
        var clock = new MutableTimeProvider(Start.AddHours(2));

        await using (var firstDb = new PredictionMarketDbContext(dbOptions))
        {
            SeedHour(firstDb);
            await firstDb.SaveChangesAsync();
            var firstProvider = CreateProvider(firstDb, handler, clock);

            var first = await firstProvider.FetchFinalAsync("EUR-USD", "1h", Start, Start.AddHours(1));

            Assert.False(first.IsAvailable);
            Assert.Equal(1, await firstDb.TwelveDataRestObservations.CountAsync());
        }

        clock.Advance(TimeSpan.FromSeconds(3));
        await using var restartedDb = new PredictionMarketDbContext(dbOptions);
        var restartedProvider = CreateProvider(restartedDb, handler, clock);

        var result = await restartedProvider.FetchFinalAsync("EUR-USD", "1h", Start, Start.AddHours(1));

        Assert.True(result.IsAvailable);
        Assert.Equal(103.5m, result.Candle!.Close);
        Assert.Equal(2, handler.RequestCount);
        Assert.Equal(2, await restartedDb.TwelveDataRestObservations.CountAsync());
    }

    [Fact]
    public async Task Confirmed_rest_pair_replays_after_a_crash_without_another_provider_request()
    {
        var databaseName = $"twelve-provider-confirmed-replay-{Guid.NewGuid():N}";
        var root = new InMemoryDatabaseRoot();
        var dbOptions = new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase(databaseName, root).Options;
        var clock = new MutableTimeProvider(Start.AddHours(2));
        var handler = new RecordingHandler(_ => JsonHour(finalClose: 103.5m));

        await using (var firstDb = new PredictionMarketDbContext(dbOptions))
        {
            var provider = CreateProvider(firstDb, handler, clock);

            Assert.False((await provider.FetchFinalAsync(
                "EUR-USD", "1h", Start, Start.AddHours(1))).IsAvailable);
            Assert.Empty(await firstDb.QuoteCandles.AsNoTracking().ToListAsync());
            clock.Advance(TimeSpan.FromSeconds(3));
            Assert.True((await provider.FetchFinalAsync(
                "EUR-USD", "1h", Start, Start.AddHours(1))).IsAvailable);
            Assert.Equal(2, handler.RequestCount);
            Assert.Equal(4, await firstDb.QuoteCandles.CountAsync(candle => candle.Interval == "15m"));
            Assert.Equal(1, await firstDb.QuoteCandles.CountAsync(candle => candle.Interval == "1h"));
        }

        await using var restartedDb = new PredictionMarketDbContext(dbOptions);
        var offlineHandler = new RecordingHandler(_ =>
            throw new InvalidOperationException("Confirmed replay must not call Twelve Data."));
        var restartedProvider = CreateProvider(restartedDb, offlineHandler, clock);

        var replay = await restartedProvider.FetchFinalAsync(
            "EUR-USD", "1h", Start, Start.AddHours(1));

        Assert.True(replay.IsAvailable);
        Assert.Equal(103.5m, replay.Candle!.Close);
        Assert.NotEqual(replay.Candle.SourceUrl, replay.Candle.VerificationSourceUrl);
        Assert.Equal(0, offlineHandler.RequestCount);
        Assert.Equal(2, await restartedDb.TwelveDataRestObservations.CountAsync());
    }

    [Fact]
    public async Task Postgres_window_lock_rechecks_an_intervening_uncommitted_observation()
    {
        await using var database = await PostgresProviderDatabase.TryCreateAsync();
        if (database is null) return;

        var clock = new MutableTimeProvider(Start.AddHours(2));
        await using (var seedDb = database.CreateDbContext())
        {
            var first = await CreateProvider(seedDb,
                    new RecordingHandler(_ => JsonHour(finalClose: 103.5m)), clock)
                .FetchFinalAsync("EUR-USD", "1h", Start, Start.AddHours(1));
            Assert.False(first.IsAvailable);
        }

        clock.Advance(TimeSpan.FromSeconds(6));
        var applicationName = $"twelve-rest-race-{Guid.NewGuid():N}";
        await using var interveningDb = database.CreateDbContext();
        await using var interveningTransaction = await interveningDb.Database.BeginTransactionAsync();
        await AcquireObservationLockAsync(interveningDb, TwelveDataReferencePriceProvider.RestObservationLockName(
            "EUR-USD", "1h", Start));
        interveningDb.TwelveDataRestObservations.Add(TwelveDataRestObservation.Create(
            "EUR-USD", "1h", Start, Start.AddHours(1), new string('b', 64), 4,
            100m, 105m, 99m, 103.25m, 4m,
            "https://api.twelvedata.com/time_series?intervening=b", clock.GetUtcNow().AddSeconds(-3)));
        await interveningDb.SaveChangesAsync();

        await using var competingDb = database.CreateDbContext(applicationName);
        var handler = new RecordingHandler(_ => JsonHour(finalClose: 103.5m));
        var fetch = CreateProvider(competingDb, handler, clock)
            .FetchFinalAsync("EUR-USD", "1h", Start, Start.AddHours(1));
        await using var inspector = await database.OpenAsync();
        var waitedForWindowLock = await WaitForAdvisoryLockAsync(inspector, applicationName);
        var fetchedBeforeLockRelease = handler.RequestCount == 1;

        await interveningTransaction.CommitAsync();
        var result = await fetch.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(waitedForWindowLock, "The competing provider never waited for the per-window advisory lock.");
        Assert.True(fetchedBeforeLockRelease, "Twelve Data REST I/O must finish before the database lock is taken.");
        Assert.False(result.IsAvailable);
        Assert.Contains("changed", result.RetryableError!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, handler.RequestCount);
        await using var verificationDb = database.CreateDbContext();
        Assert.Empty(await verificationDb.QuoteCandles.AsNoTracking().ToListAsync());
        var remaining = await verificationDb.TwelveDataRestObservations.AsNoTracking().SingleAsync();
        Assert.Equal(103.5m, remaining.Close);
    }

    [Fact]
    public async Task Postgres_lock_wait_does_not_turn_a_near_simultaneous_rest_response_into_confirmation()
    {
        await using var database = await PostgresProviderDatabase.TryCreateAsync();
        if (database is null) return;

        var clock = new MutableTimeProvider(Start.AddHours(2));
        string fingerprint;
        await using (var fingerprintDb = CreateDb())
        {
            await CreateProvider(fingerprintDb,
                    new RecordingHandler(_ => JsonHour(finalClose: 103.5m)), clock)
                .FetchFinalAsync("EUR-USD", "1h", Start, Start.AddHours(1));
            fingerprint = await fingerprintDb.TwelveDataRestObservations.AsNoTracking()
                .Select(observation => observation.SeriesFingerprint)
                .SingleAsync();
        }

        await using var firstDb = database.CreateDbContext();
        await using var firstTransaction = await firstDb.Database.BeginTransactionAsync();
        await AcquireObservationLockAsync(firstDb, TwelveDataReferencePriceProvider.RestObservationLockName(
            "EUR-USD", "1h", Start));
        firstDb.TwelveDataRestObservations.Add(TwelveDataRestObservation.Create(
            "EUR-USD", "1h", Start, Start.AddHours(1), fingerprint, 4,
            100m, 105m, 99m, 103.5m, 4m,
            "https://api.twelvedata.com/time_series?first=a", clock.GetUtcNow().AddSeconds(-1)));
        await firstDb.SaveChangesAsync();

        var applicationName = $"twelve-rest-timestamp-race-{Guid.NewGuid():N}";
        await using var competingDb = database.CreateDbContext(applicationName);
        var handler = new RecordingHandler(_ => JsonHour(finalClose: 103.5m));
        var fetch = CreateProvider(competingDb, handler, clock)
            .FetchFinalAsync("EUR-USD", "1h", Start, Start.AddHours(1));
        await using var inspector = await database.OpenAsync();
        var waitedForWindowLock = await WaitForAdvisoryLockAsync(inspector, applicationName);
        var fetchedBeforeLockRelease = handler.RequestCount == 1;

        clock.Advance(TimeSpan.FromSeconds(3));
        await firstTransaction.CommitAsync();
        var result = await fetch.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(waitedForWindowLock, "The competing provider never waited for the per-window advisory lock.");
        Assert.True(fetchedBeforeLockRelease, "Twelve Data REST I/O must finish before the database lock is taken.");
        Assert.False(result.IsAvailable);
        Assert.Contains("stability delay", result.RetryableError!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, handler.RequestCount);
        await using var verificationDb = database.CreateDbContext();
        Assert.Empty(await verificationDb.QuoteCandles.AsNoTracking().ToListAsync());
        Assert.Equal(1, await verificationDb.TwelveDataRestObservations.AsNoTracking().CountAsync());
    }

    [Fact]
    public async Task Postgres_early_changed_rest_response_replaces_the_hidden_candidate_without_waiting()
    {
        await using var database = await PostgresProviderDatabase.TryCreateAsync();
        if (database is null) return;

        var clock = new MutableTimeProvider(Start.AddHours(2));
        var firstObservedAt = clock.GetUtcNow();
        await using var firstDb = database.CreateDbContext();
        await using var firstTransaction = await firstDb.Database.BeginTransactionAsync();
        await AcquireObservationLockAsync(firstDb, TwelveDataReferencePriceProvider.RestObservationLockName(
            "EUR-USD", "1h", Start));
        firstDb.TwelveDataRestObservations.Add(TwelveDataRestObservation.Create(
            "EUR-USD", "1h", Start, Start.AddHours(1), new string('a', 64), 4,
            100m, 105m, 99m, 103.5m, 4m,
            "https://api.twelvedata.com/time_series?first=a", firstObservedAt));
        await firstDb.SaveChangesAsync();

        clock.Advance(TimeSpan.FromSeconds(1));
        var fetchedAt = clock.GetUtcNow();
        var applicationName = $"twelve-rest-early-change-{Guid.NewGuid():N}";
        await using var competingDb = database.CreateDbContext(applicationName);
        var handler = new RecordingHandler(_ => JsonHour(finalClose: 103.25m));
        var fetch = CreateProvider(competingDb, handler, clock)
            .FetchFinalAsync("EUR-USD", "1h", Start, Start.AddHours(1));
        await using var inspector = await database.OpenAsync();
        var waitedForWindowLock = await WaitForAdvisoryLockAsync(inspector, applicationName);
        var fetchedBeforeLockRelease = handler.RequestCount == 1;

        clock.Advance(TimeSpan.FromSeconds(3));
        await firstTransaction.CommitAsync();
        var result = await fetch.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(waitedForWindowLock, "The competing provider never waited for the per-window advisory lock.");
        Assert.True(fetchedBeforeLockRelease, "Twelve Data REST I/O must finish before the database lock is taken.");
        Assert.False(result.IsAvailable);
        Assert.Contains("changed", result.RetryableError!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, handler.RequestCount);
        await using var verificationDb = database.CreateDbContext();
        Assert.Empty(await verificationDb.QuoteCandles.AsNoTracking().ToListAsync());
        var remaining = await verificationDb.TwelveDataRestObservations.AsNoTracking().SingleAsync();
        Assert.Equal(103.25m, remaining.Close);
        Assert.Equal(fetchedAt, remaining.ObservedAt);
    }

    [Fact]
    public async Task Period_start_uses_first_live_tick_without_waiting_for_15m_close_or_rest()
    {
        await using var db = CreateDb();
        var liveQuotes = new TwelveDataLiveQuoteStore();
        liveQuotes.Record(new TwelveDataPriceEvent("EUR-USD", "EUR/USD", Start.AddSeconds(1), 100.25m,
            null, null, null, "Forex", null, "Forex", "USD", "EUR", "USD"));
        var subscriptions = ActiveSubscriptions(Start, "EUR-USD");
        var handler = new RecordingHandler(_ => throw new InvalidOperationException("REST must not run"));
        var provider = CreateProvider(db, handler, new FixedTimeProvider(Start.AddMinutes(2)), liveQuotes,
            subscriptions);

        var result = await provider.FetchPeriodStartAsync("EUR-USD", "1h", Start, Start.AddHours(1));

        Assert.True(result.IsAvailable);
        Assert.Equal(100.25m, result.Candle!.Open);
        Assert.StartsWith("quote-live://twelvedata/", result.Candle.SourceUrl, StringComparison.Ordinal);
        Assert.Null(handler.RequestUri);
    }

    [Fact]
    public async Task Period_start_rejects_a_late_live_tick_when_the_websocket_did_not_cover_the_boundary()
    {
        await using var db = CreateDb();
        var liveQuotes = new TwelveDataLiveQuoteStore();
        liveQuotes.Record(new TwelveDataPriceEvent("EUR-USD", "EUR/USD", Start.AddMinutes(2), 100.25m,
            null, null, null, "Forex", null, "Forex", "USD", "EUR", "USD"));
        var subscriptions = ActiveSubscriptions(Start.AddMinutes(2), "EUR-USD");
        var handler = new RecordingHandler(_ => JsonMinute("EUR/USD", 100.10m));
        var provider = CreateProvider(db, handler, new FixedTimeProvider(Start.AddMinutes(2)), liveQuotes,
            subscriptions);

        var result = await provider.FetchPeriodStartAsync("EUR-USD", "1h", Start, Start.AddHours(1));

        Assert.True(result.IsAvailable);
        Assert.Equal(100.10m, result.Candle!.Open);
        Assert.Contains("interval=1min", result.Candle.SourceUrl!, StringComparison.Ordinal);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task Active_subscription_without_a_boundary_tick_uses_the_closed_exact_minute_fallback()
    {
        await using var db = CreateDb();
        var subscriptions = ActiveSubscriptions(Start, "EUR-USD");
        var handler = new RecordingHandler(_ => JsonMinute("EUR/USD", 100.10m));
        var provider = CreateProvider(db, handler, new FixedTimeProvider(Start.AddMinutes(2)),
            subscriptions: subscriptions);

        var result = await provider.FetchPeriodStartAsync("EUR-USD", "1h", Start, Start.AddHours(1));

        Assert.True(result.IsAvailable);
        Assert.Equal(100.10m, result.Candle!.Open);
        Assert.Contains("interval=1min", result.Candle.SourceUrl!, StringComparison.Ordinal);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task Period_start_waits_for_exact_first_minute_before_rest_fallback()
    {
        await using var db = CreateDb();
        var subscriptions = FailedSubscriptions("XAU-USD");
        var handler = new RecordingHandler(_ => throw new InvalidOperationException("REST must not run"));
        var provider = CreateProvider(db, handler, new FixedTimeProvider(Start.AddSeconds(59)),
            subscriptions: subscriptions);

        var result = await provider.FetchPeriodStartAsync("XAU-USD", "1h", Start, Start.AddHours(1));

        Assert.False(result.IsAvailable);
        Assert.Contains("after the first 1m candle closes", result.RetryableError!,
            StringComparison.OrdinalIgnoreCase);
        Assert.Null(handler.RequestUri);
    }

    [Fact]
    public async Task Pending_subscription_uses_exact_first_minute_after_the_acknowledgement_deadline()
    {
        await using var db = CreateDb();
        var subscriptions = new TwelveDataSubscriptionState();
        subscriptions.BeginConnection(["EUR-USD"]);
        var handler = new RecordingHandler(_ => JsonMinute("EUR/USD", 100.10m));
        var provider = CreateProvider(db, handler, new FixedTimeProvider(Start.AddMinutes(2)),
            subscriptions: subscriptions);

        var result = await provider.FetchPeriodStartAsync("EUR-USD", "1h", Start, Start.AddHours(1));

        Assert.True(result.IsAvailable);
        Assert.Equal(100.10m, result.Candle!.Open);
        Assert.Contains("interval=1min", result.Candle.SourceUrl!, StringComparison.Ordinal);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task Connected_unavailable_subscription_waits_until_the_exact_first_minute_closes()
    {
        await using var db = CreateDb();
        var liveQuotes = new TwelveDataLiveQuoteStore();
        liveQuotes.Record(new TwelveDataPriceEvent("XAU-USD", "XAU/USD", Start, 2550m,
            null, null, null, "Precious Metal", null, "Precious Metal", "USD", "XAU", "USD"));
        var subscriptions = ActiveSubscriptions(Start, "XAU-USD");
        var handler = new RecordingHandler(_ => throw new InvalidOperationException("REST must not run"));
        var provider = CreateProvider(db, handler, new FixedTimeProvider(Start.AddMinutes(1).AddTicks(-1)),
            liveQuotes, subscriptions);

        var result = await provider.FetchPeriodStartAsync("EUR-USD", "1h", Start, Start.AddHours(1));

        Assert.False(result.IsAvailable);
        Assert.Contains("subscription unavailable", result.RetryableError!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("after the first 1m candle closes", result.RetryableError!,
            StringComparison.OrdinalIgnoreCase);
        Assert.Null(handler.RequestUri);
    }

    [Fact]
    public async Task Connected_unavailable_subscription_uses_exact_minute_at_the_boundary()
    {
        await using var db = CreateDb();
        var liveQuotes = new TwelveDataLiveQuoteStore();
        liveQuotes.Record(new TwelveDataPriceEvent("XAU-USD", "XAU/USD", Start, 2550m,
            null, null, null, "Precious Metal", null, "Precious Metal", "USD", "XAU", "USD"));
        var subscriptions = ActiveSubscriptions(Start, "XAU-USD");
        var handler = new RecordingHandler(_ => JsonMinute("EUR/USD", 100.10m));
        var provider = CreateProvider(db, handler, new FixedTimeProvider(Start.AddMinutes(1)),
            liveQuotes, subscriptions);

        var result = await provider.FetchPeriodStartAsync("EUR-USD", "1h", Start, Start.AddHours(1));

        Assert.True(result.IsAvailable);
        Assert.Equal(100.10m, result.Candle!.Open);
        Assert.Contains("interval=1min", result.Candle.SourceUrl!, StringComparison.Ordinal);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task Failed_subscription_uses_exact_first_minute_open_as_period_start()
    {
        await using var db = CreateDb();
        var handler = new RecordingHandler(_ => JsonMinute("XAU/USD", 2550m));
        var provider = CreateProvider(db, handler, new FixedTimeProvider(Start.AddMinutes(2)),
            subscriptions: FailedSubscriptions("XAU-USD"));

        var result = await provider.FetchPeriodStartAsync("XAU-USD", "1h", Start, Start.AddHours(1));

        Assert.True(result.IsAvailable);
        Assert.Equal(2550m, result.Candle!.Open);
        Assert.Contains("interval=1min", result.Candle.SourceUrl!, StringComparison.Ordinal);
        Assert.Contains("end_date=2026-08-13%2012%3A00%3A00", handler.RequestUri!.Query,
            StringComparison.Ordinal);
        Assert.Equal("apikey", handler.Authorization?.Scheme);
    }

    [Fact]
    public async Task Failed_symbol_minute_batch_is_reused_across_periods_with_the_same_boundary()
    {
        var boundary = new DateTimeOffset(2026, 8, 13, 0, 0, 0, TimeSpan.Zero);
        await using var db = CreateDb();
        var handler = new RecordingHandler(_ => JsonMinute("XAU/USD", 2550m, boundary));
        var provider = CreateProvider(db, handler, new FixedTimeProvider(boundary.AddMinutes(2)),
            subscriptions: FailedSubscriptions("XAU-USD"));

        var hour = await provider.FetchPeriodStartAsync("XAU-USD", "1h", boundary, boundary.AddHours(1));
        var day = await provider.FetchPeriodStartAsync("XAU-USD", "1d", boundary, boundary.AddDays(1));

        Assert.True(hour.IsAvailable);
        Assert.True(day.IsAvailable);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task Rest_period_start_shares_a_missing_minute_between_worker_scopes_then_reads_it_again()
    {
        var clock = new MutableClock(Start.AddMinutes(1));
        var cache = new TwelveDataPeriodStartCache();
        var requests = 0;
        var handler = new RecordingHandler(_ => ++requests < 2
            ? """{"status":"error","code":400,"message":"No data is available on the specified dates."}"""
            : JsonMinute("EUR/USD", 1.25m));
        var options = Options(apiKeyRequired: true);
        var rest = new TwelveDataRestClient(new HttpClient(handler), options, new TwelveDataCreditLimiter(clock));
        async Task<ReferencePriceFetchResult> Read()
        {
            await using var db = CreateDb();
            var provider = new TwelveDataReferencePriceProvider(db, rest, options, clock, new(),
                FailedSubscriptions("EUR-USD"), cache);
            return await provider.FetchPeriodStartAsync("EUR-USD", "1h", Start, Start.AddHours(1));
        }
        Assert.False((await Read()).IsAvailable);
        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.False((await Read()).IsAvailable);
        Assert.Equal(1, requests);
        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.True((await Read()).IsAvailable);
        Assert.Equal(2, requests);
    }

    [Fact]
    public async Task Postgres_yearly_resolution_resumes_chunks_after_restart_on_one_credit_per_minute()
    {
        await using var database = await PostgresProviderDatabase.TryCreateAsync();
        if (database is null) return;
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var end = start.AddYears(1);
        var clock = new MutableClock(end.AddHours(1));
        var options = TwelveDataRestOptions.Read(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["TwelveData:ApiKey"] = Secret, ["TwelveData:CreditsPerMinute"] = "1" }).Build(), true);
        var limiter = new TwelveDataCreditLimiter(clock, creditsPerMinute: 1);
        var requestedStarts = new List<DateTimeOffset>();
        var handler = new RecordingHandler(request =>
        {
            var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri!.Query);
            var cursor = DateTimeOffset.ParseExact(query["start_date"]!, "yyyy-MM-dd HH:mm:ss",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal);
            requestedStarts.Add(cursor);
            return JsonSparse((cursor, 10m, 12m, 9m, 11m));
        });
        ReferencePriceFetchResult? result = null;
        for (var attempt = 0; attempt < 16; attempt++)
        {
            await using var db = database.CreateDbContext();
            var rest = new TwelveDataRestClient(new HttpClient(handler, disposeHandler: false), options, limiter);
            var provider = new TwelveDataReferencePriceProvider(db, rest, options, clock, new(), new());
            result = await provider.FetchFinalAsync("EUR-USD", "1y", start, end);
            if (attempt < 15) Assert.False(result.IsAvailable);
            clock.Advance(TimeSpan.FromMinutes(1));
        }
        Assert.True(result!.IsAvailable, result.RetryableError);
        Assert.Equal(16, requestedStarts.Count);
        Assert.Equal(requestedStarts.Take(8), requestedStarts.Skip(8));
        Assert.Equal(8, requestedStarts.Distinct().Count());
        await using var verified = database.CreateDbContext();
        Assert.Equal(2, await verified.TwelveDataRestObservations.CountAsync());
        Assert.Empty(await verified.Set<TwelveDataRestChunk>().ToListAsync());
    }

    [Fact]
    public async Task Rest_client_redacts_secret_from_failures_and_never_puts_it_in_uri()
    {
        var options = Options(apiKeyRequired: true);
        var handler = new RecordingHandler(_ => throw new HttpRequestException($"provider echoed {Secret}"));
        var client = new TwelveDataRestClient(
            new HttpClient(handler) { BaseAddress = options.RestBaseAddress },
            options,
            new TwelveDataCreditLimiter(TimeProvider.System));

        var result = await client.FetchExact15MinutesAsync(["EUR-USD"], Start, Start.AddMinutes(15));

        Assert.Contains("[redacted]", result.Data.Errors["EUR-USD"], StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, result.Data.Errors["EUR-USD"], StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, result.EvidenceSource, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, handler.RequestUri!.ToString(), StringComparison.Ordinal);
        Assert.Equal(Secret, handler.Authorization?.Parameter);
    }

    [Fact]
    public async Task Public_rest_client_rejects_legacy_symbols_before_sending_a_request()
    {
        var options = Options(apiKeyRequired: true);
        var handler = new RecordingHandler(_ => throw new InvalidOperationException("REST must not run"));
        var client = new TwelveDataRestClient(
            new HttpClient(handler) { BaseAddress = options.RestBaseAddress }, options,
            new TwelveDataCreditLimiter(TimeProvider.System));

        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.FetchAvailable15MinutesAsync(["GBP-USD"], Start, Start.AddMinutes(15)));
        Assert.Equal(0, handler.RequestCount);
    }

    [Fact]
    public async Task Rest_client_stops_a_chunked_year_request_after_the_first_provider_error()
    {
        var options = Options(apiKeyRequired: true);
        var handler = new RecordingHandler(_ => "{\"status\":\"error\",\"message\":\"not available\"}");
        var client = new TwelveDataRestClient(
            new HttpClient(handler) { BaseAddress = options.RestBaseAddress }, options,
            new TwelveDataCreditLimiter(TimeProvider.System));

        var result = await client.FetchExact15MinutesAsync(
            TwelveDataSymbols.SupportedInternalSymbols, Start, Start.AddYears(1));

        Assert.Equal(2, result.Data.Errors.Count);
        Assert.All(result.Data.Errors.Values,
            error => Assert.Contains("not available", error, StringComparison.Ordinal));
        Assert.Contains("outputsize=5000", result.EvidenceSource, StringComparison.Ordinal);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public void Configuration_requires_secret_only_when_forex_automation_is_enabled()
    {
        var empty = new ConfigurationBuilder().Build();

        Assert.NotNull(TwelveDataRestOptions.Read(empty, apiKeyRequired: false));
        var error = Assert.Throws<InvalidOperationException>(() =>
            TwelveDataRestOptions.Read(empty, apiKeyRequired: true));
        Assert.Contains("TwelveData:ApiKey", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, error.ToString(), StringComparison.Ordinal);
        Assert.Equal(Secret, Options(apiKeyRequired: true).ApiKey);
    }

    [Fact]
    public async Task Router_preserves_legacy_default_and_returns_retryable_for_unknown_identity()
    {
        await using var db = CreateDb();
        var options = Options(apiKeyRequired: true);
        var rest = new TwelveDataRestClient(
            new HttpClient(new RecordingHandler(_ => JsonHour())) { BaseAddress = options.RestBaseAddress },
            options,
            new TwelveDataCreditLimiter(TimeProvider.System));
        var binance = new BinanceReferencePriceProvider(
            new HttpClient(new RecordingHandler(_ => "[]")) { BaseAddress = new Uri("https://primary.test/") },
            new HttpClient(new RecordingHandler(_ => "[]")) { BaseAddress = new Uri("https://verification.test/") });
        var mock = new MockReferencePriceProvider();
        var router = new ReferencePriceProviderRouter(mock, binance,
            new TwelveDataReferencePriceProvider(db, rest, options, TimeProvider.System,
                new TwelveDataLiveQuoteStore(), new TwelveDataSubscriptionState()), mock);

        var legacy = await router.FetchHourlyAsync("BTC-USDT", Start, Start.AddHours(1));
        var unknown = await ((IReferencePriceProviderRouter)router).FetchFinalAsync(
            "other", "EUR-USD", "1h", Start, Start.AddHours(1));

        var live = new ReferencePriceProviderRouter(binance, binance,
            new TwelveDataReferencePriceProvider(db, rest, options, TimeProvider.System, new(), new()), mock);
        Assert.False((await live.FetchFinalAsync("mock", "BTC-USDT", "1h", Start, Start.AddHours(1))).IsAvailable);
        Assert.False((await router.FetchPeriodStartAsync("binance", "BTC-USDT", "1h", Start, Start.AddHours(1))).IsAvailable);
        Assert.Equal("mock", router.Name);
        Assert.True(legacy.IsAvailable);
        Assert.False(unknown.IsAvailable);
        Assert.Contains("Unknown", unknown.RetryableError!, StringComparison.Ordinal);
    }

    private static TwelveDataReferencePriceProvider CreateProvider(PredictionMarketDbContext db,
        RecordingHandler handler, TimeProvider? clock = null, TwelveDataLiveQuoteStore? liveQuotes = null,
        TwelveDataSubscriptionState? subscriptions = null)
    {
        var options = Options(apiKeyRequired: true);
        clock ??= new FixedTimeProvider(Start.AddHours(2));
        var rest = new TwelveDataRestClient(
            new HttpClient(handler) { BaseAddress = options.RestBaseAddress },
            options,
            new TwelveDataCreditLimiter(clock));
        return new TwelveDataReferencePriceProvider(db, rest, options, clock,
            liveQuotes ?? new TwelveDataLiveQuoteStore(), subscriptions ?? new TwelveDataSubscriptionState());
    }

    private static TwelveDataRestOptions Options(bool apiKeyRequired) =>
        TwelveDataRestOptions.Read(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["TwelveData:ApiKey"] = Secret,
                ["TwelveData:StabilityDelaySeconds"] = "2"
            }).Build(), apiKeyRequired);

    private static PredictionMarketDbContext CreateDb() => new(
        new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"twelve-provider-{Guid.NewGuid()}").Options);

    private static async Task AcquireObservationLockAsync(PredictionMarketDbContext db, string lockName)
    {
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        var transaction = (NpgsqlTransaction)db.Database.CurrentTransaction!.GetDbTransaction();
        await using var command = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(hashtextextended(@lock_name, 0))", connection, transaction);
        command.Parameters.AddWithValue("lock_name", lockName);
        await command.ExecuteScalarAsync();
    }

    private static async Task<bool> WaitForAdvisoryLockAsync(NpgsqlConnection connection,
        string applicationName)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT EXISTS (
                SELECT 1
                FROM pg_stat_activity
                WHERE datname = current_database()
                  AND application_name = @application_name
                  AND wait_event_type = 'Lock'
                  AND wait_event = 'advisory')
            """, connection);
        command.Parameters.AddWithValue("application_name", applicationName);
        for (var attempt = 0; attempt < 100; attempt++)
        {
            if ((bool)(await command.ExecuteScalarAsync())!) return true;
            await Task.Delay(25);
        }
        return false;
    }

    private static void SeedHour(PredictionMarketDbContext db, int? skipIndex = null)
    {
        for (var index = 0; index < 4; index++)
        {
            if (skipIndex == index) continue;
            db.QuoteCandles.Add(QuoteCandle.Create("twelvedata", "EUR-USD", "15m",
                Start.AddMinutes(index * 15), Start.AddMinutes((index + 1) * 15),
                100m + index, 102m + index, 99m + index, 101m + index, 1m,
                "websocket", Start.AddHours(1).AddMinutes(1)));
        }
    }

    private static TwelveDataSubscriptionState FailedSubscriptions(params string[] failedSymbols)
    {
        var subscriptions = new TwelveDataSubscriptionState();
        subscriptions.BeginConnection(failedSymbols);
        subscriptions.Apply(new TwelveDataSubscribeStatusEvent("error", [], failedSymbols.Select(symbol =>
            new TwelveDataSubscriptionFailure(symbol, TwelveDataSymbols.ToProvider(symbol), "403", "not available"))
            .ToArray()));
        return subscriptions;
    }

    private static TwelveDataSubscriptionState ActiveSubscriptions(DateTimeOffset startedAt, params string[] symbols)
    {
        var subscriptions = new TwelveDataSubscriptionState();
        subscriptions.BeginConnection(symbols);
        subscriptions.Apply(new TwelveDataSubscribeStatusEvent("ok", symbols.Select(symbol =>
            new TwelveDataSubscriptionSuccess(symbol, TwelveDataSymbols.ToProvider(symbol))).ToArray(), []),
            startedAt);
        return subscriptions;
    }

    private static string JsonMinute(string providerSymbol, decimal open, DateTimeOffset? start = null)
    {
        var timestamp = start ?? Start;
        return FormattableString.Invariant(
            $"{{\"meta\":{{\"symbol\":\"{providerSymbol}\",\"interval\":\"1min\",\"timezone\":\"UTC\"}},\"values\":[{{\"datetime\":\"{timestamp:yyyy-MM-dd HH:mm:ss}\",\"open\":\"{open}\",\"high\":\"{open + 0.01m}\",\"low\":\"{open - 0.01m}\",\"close\":\"{open}\"}}],\"status\":\"ok\"}}");
    }

    private static string JsonHour(decimal finalClose = 104m)
        => JsonBars(0, 4, finalClose);

    private static string JsonBars(int startIndex, int count, decimal finalClose = 104m)
    {
        var values = Enumerable.Range(startIndex, count).Select(index =>
        {
            var close = index == 3 ? finalClose : 101m + index;
            var high = index == 3 ? Math.Max(105m, close) : 102m + index;
            return FormattableString.Invariant(
                $"{{\"datetime\":\"{Start.AddMinutes(index * 15):yyyy-MM-dd HH:mm:ss}\",\"open\":\"{100m + index}\",\"high\":\"{high}\",\"low\":\"{99m + index}\",\"close\":\"{close}\",\"volume\":\"1\"}}");
        });
        return $"{{\"meta\":{{\"symbol\":\"EUR/USD\",\"interval\":\"15min\",\"timezone\":\"UTC\"}},\"values\":[{string.Join(',', values)}],\"status\":\"ok\"}}";
    }

    private static string JsonSparse(params (DateTimeOffset Start, decimal Open, decimal High, decimal Low,
        decimal Close)[] bars)
    {
        var values = bars.Select(bar => FormattableString.Invariant(
            $"{{\"datetime\":\"{bar.Start:yyyy-MM-dd HH:mm:ss}\",\"open\":\"{bar.Open}\",\"high\":\"{bar.High}\",\"low\":\"{bar.Low}\",\"close\":\"{bar.Close}\"}}"));
        return $"{{\"meta\":{{\"symbol\":\"EUR/USD\",\"interval\":\"15min\",\"timezone\":\"UTC\"}},\"values\":[{string.Join(',', values)}],\"status\":\"ok\"}}";
    }

    private sealed class RecordingHandler(Func<HttpRequestMessage, string> response) : HttpMessageHandler
    {
        private int requestCount;

        public Uri? RequestUri { get; private set; }
        public AuthenticationHeaderValue? Authorization { get; private set; }
        public int RequestCount => Volatile.Read(ref requestCount);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref requestCount);
            RequestUri = request.RequestUri;
            Authorization = request.Headers.Authorization;
            var content = response(request);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(content)
            });
        }
    }

    private sealed class PostgresProviderDatabase(
        string adminConnectionString,
        string connectionString,
        string databaseName) : IAsyncDisposable
    {
        private const string Prefix = "prediction_market_twelve_rest_race_";

        public static async Task<PostgresProviderDatabase?> TryCreateAsync()
        {
            var configured = Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
                ?? Environment.GetEnvironmentVariable("ConnectionStrings:Postgres");
            if (string.IsNullOrWhiteSpace(configured)) return null;

            var databaseName = $"{Prefix}{Guid.NewGuid():N}";
            var admin = new NpgsqlConnectionStringBuilder(configured) { Database = "postgres", Pooling = false };
            var test = new NpgsqlConnectionStringBuilder(configured) { Database = databaseName, Pooling = false };
            await using var connection = new NpgsqlConnection(admin.ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{databaseName}\"", connection);
            await command.ExecuteNonQueryAsync();

            var result = new PostgresProviderDatabase(admin.ConnectionString, test.ConnectionString, databaseName);
            try
            {
                await using var db = result.CreateDbContext();
                await db.Database.MigrateAsync();
                return result;
            }
            catch
            {
                await result.DisposeAsync();
                throw;
            }
        }

        public PredictionMarketDbContext CreateDbContext(string? applicationName = null)
        {
            var connection = new NpgsqlConnectionStringBuilder(connectionString)
            {
                ApplicationName = applicationName ?? "twelve-rest-race"
            };
            return new PredictionMarketDbContext(
                new DbContextOptionsBuilder<PredictionMarketDbContext>().UseNpgsql(connection.ConnectionString).Options);
        }

        public async Task<NpgsqlConnection> OpenAsync()
        {
            var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync();
            return connection;
        }

        public async ValueTask DisposeAsync()
        {
            if (!databaseName.StartsWith(Prefix, StringComparison.Ordinal) ||
                !Guid.TryParseExact(databaseName[Prefix.Length..], "N", out _)) return;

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
