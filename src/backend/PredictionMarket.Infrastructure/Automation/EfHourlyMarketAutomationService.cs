using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Safety;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Automation;

internal sealed class EfHourlyMarketAutomationService(
    PredictionMarketDbContext db,
    IOrderCommandService orderCommands,
    IReferencePriceProvider referencePrices,
    IConfiguration configuration,
    TimeProvider clock,
    ILogger<EfHourlyMarketAutomationService> logger) : IHourlyMarketAutomationService
{
    // Both v2 loops take a shared compatibility lock. They can run together, while an old worker's
    // exclusive v1 lock excludes both sides during a rolling deploy.
    private const string LegacyCompatibilityLockName = "prediction-market:hourly-automation:v1";
    private const string ProvisioningAdvisoryLockName = "prediction-market:hourly-provisioning:v2";
    private const string MaintenanceAdvisoryLockName = "prediction-market:hourly-maintenance:v2";

    public async Task<HourlyAutomationCycleResult> RunProvisioningCycleAsync(CancellationToken cancellationToken = default)
    {
        var settings = HourlyAutomationSettings.Read(configuration);
        if (!settings.Enabled) return new HourlyAutomationCycleResult(false, false, 0, 0, 0, 0, 0, 0, 0);
        if (!await TryAcquireCycleLocksAsync(ProvisioningAdvisoryLockName, cancellationToken))
        {
            await db.Database.CloseConnectionAsync();
            return new HourlyAutomationCycleResult(true, false, 0, 0, 0, 0, 0, 0, 0);
        }

        var created = 0;
        var failed = 0;
        try
        {
            try
            {
                created = await EnsureCurrentMarketsAsync(settings, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failed++; db.ChangeTracker.Clear(); logger.LogError(exception, "Hourly automation could not provision the current window");
            }

            return new HourlyAutomationCycleResult(true, true, created, 0, 0, 0, 0, 0, failed);
        }
        finally { await ReleaseCycleLocksAsync(ProvisioningAdvisoryLockName, CancellationToken.None); }
    }

    public async Task<HourlyAutomationCycleResult> RunMaintenanceCycleAsync(CancellationToken cancellationToken = default)
    {
        var settings = HourlyAutomationSettings.Read(configuration);
        if (!settings.Enabled) return new HourlyAutomationCycleResult(false, false, 0, 0, 0, 0, 0, 0, 0);
        if (!await TryAcquireCycleLocksAsync(MaintenanceAdvisoryLockName, cancellationToken))
        {
            await db.Database.CloseConnectionAsync();
            return new HourlyAutomationCycleResult(true, false, 0, 0, 0, 0, 0, 0, 0);
        }

        var opened = 0; var closed = 0; var resolutions = 0; var completed = 0; var retried = 0; var failed = 0;
        try
        {
            try
            {
                completed += await RetireUnopenedForwardMarketsAsync(clock.GetUtcNow().ToUniversalTime(), cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failed++; db.ChangeTracker.Clear(); logger.LogError(exception, "Hourly automation legacy-forward retirement pass failed");
            }

            try
            {
                var lifecycle = await AdvanceLifecycleAsync(settings, cancellationToken);
                opened += lifecycle.Opened; closed += lifecycle.Closed; completed += lifecycle.Completed; retried += lifecycle.Retried; failed += lifecycle.Failed;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failed++; db.ChangeTracker.Clear(); logger.LogError(exception, "Hourly automation lifecycle pass failed");
            }

            try
            {
                var resolution = await ResolveDueMarketsAsync(settings, cancellationToken);
                resolutions += resolution.Resolved; retried += resolution.Retried; failed += resolution.Failed;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failed++; db.ChangeTracker.Clear(); logger.LogError(exception, "Hourly automation resolution pass failed");
            }

            return new HourlyAutomationCycleResult(true, true, 0, opened, closed, resolutions, completed, retried, failed);
        }
        finally { await ReleaseCycleLocksAsync(MaintenanceAdvisoryLockName, CancellationToken.None); }
    }

    internal async Task<int> EnsureCurrentMarketsAsync(HourlyAutomationSettings settings, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().ToUniversalTime();
        var window = HourlyWindowPlanner.CurrentUtcWindow(now, settings.EffectiveCreationGrace);
        if (window is null) return 0;
        var targets = settings.Symbols.Select(symbol => new
        {
            Symbol = symbol,
            Window = window,
            Key = HourlyWindowPlanner.LiveAutomationKey(symbol, window.ObservationStart),
            LegacyKey = HourlyWindowPlanner.AutomationKey(symbol, window.ObservationStart)
        }).ToArray();
        var targetKeys = targets.SelectMany(x => new[] { x.Key, x.LegacyKey }).ToArray();
        var existing = await (from job in db.HourlyMarketJobs.AsNoTracking()
                              join market in db.Markets.AsNoTracking() on job.MarketId equals market.Id
                              where targetKeys.Contains(job.AutomationKey)
                              select new { Job = job, Market = market }).ToListAsync(cancellationToken);
        var missing = targets.Where(target =>
                existing.All(row => row.Job.AutomationKey != target.Key) &&
                existing.All(row => row.Job.AutomationKey != target.LegacyKey ||
                                    !IsLiveWindowContract(row.Job, row.Market)))
            .OrderBy(x => x.Symbol).ToArray();
        if (missing.Length == 0) return 0;

        var quotes = new Dictionary<string, ReferenceCandleData>(StringComparer.Ordinal);
        foreach (var target in missing)
        {
            ReferencePriceFetchResult fetch;
            try { fetch = await referencePrices.FetchPeriodStartAsync(target.Symbol, target.Window.ObservationStart, target.Window.ObservationEnd, cancellationToken); }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                fetch = ReferencePriceFetchResult.Retryable($"{referencePrices.Name} period-start provider failed: {exception.Message}");
            }
            if (!fetch.IsAvailable || fetch.Candle is null)
            {
                logger.LogWarning("Hourly automation skipped {Symbol} for {Window}: {Error}",
                    target.Symbol, target.Window.ObservationStart, fetch.RetryableError);
                continue;
            }
            if (!string.Equals(fetch.Candle.Provider, referencePrices.Name, StringComparison.OrdinalIgnoreCase) ||
                fetch.Candle.Symbol != target.Symbol || fetch.Candle.Open <= 0 ||
                fetch.Candle.WindowStart != target.Window.ObservationStart || fetch.Candle.WindowEnd != target.Window.ObservationEnd)
            {
                logger.LogWarning("Hourly automation skipped {Symbol}: period-start candle identity or open was invalid.", target.Symbol);
                continue;
            }
            quotes[target.Symbol] = fetch.Candle;
        }
        if (quotes.Count == 0) return 0;
        if (!IsWithinCreationDeadline(window, settings.EffectiveCreationGrace, clock.GetUtcNow()))
        {
            logger.LogWarning("Hourly automation skipped {Window}: period-start quotes arrived after the creation deadline.",
                window.ObservationStart);
            return 0;
        }

        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        try
        {
            await PlatformSafetyGate.AcquireSharedAndEnsureOperationalAsync(db, cancellationToken);
            var marketMaker = await LockFirstMarketMakerAsync(cancellationToken)
                ?? throw new DomainException("Seeded system market-maker account is required for hourly automation.");
            var category = await db.Categories.SingleOrDefaultAsync(x => x.Slug == "crypto", cancellationToken);
            if (category is null)
            {
                category = Category.Create("crypto", "Криптовалюты"); category.Update("Криптовалюты", 0, true); db.Categories.Add(category);
            }

            var eventSlugs = missing.Select(x => HourlyWindowPlanner.DailyEventSlug(x.Window.ObservationStart)).Distinct().ToArray();
            var events = await db.Events.Where(x => x.CategoryId == category.Id && eventSlugs.Contains(x.Slug))
                .ToDictionaryAsync(x => x.Slug, cancellationToken);
            var creationNow = clock.GetUtcNow().ToUniversalTime();
            if (!IsWithinCreationDeadline(window, settings.EffectiveCreationGrace, creationNow))
            {
                if (transaction is not null) await transaction.RollbackAsync(CancellationToken.None);
                db.ChangeTracker.Clear();
                return 0;
            }
            var created = 0;
            foreach (var target in missing)
            {
                if (!quotes.TryGetValue(target.Symbol, out var candle)) continue;
                var identityRows = await (from existingJob in db.HourlyMarketJobs.AsNoTracking()
                                          join existingMarket in db.Markets.AsNoTracking() on existingJob.MarketId equals existingMarket.Id
                                          where existingJob.AutomationKey == target.Key || existingJob.AutomationKey == target.LegacyKey
                                          select new { Job = existingJob, Market = existingMarket }).ToListAsync(cancellationToken);
                if (identityRows.Any(row => row.Job.AutomationKey == target.Key) ||
                    identityRows.Any(row => row.Job.AutomationKey == target.LegacyKey &&
                                            IsLiveWindowContract(row.Job, row.Market)))
                    continue;
                var eventSlug = HourlyWindowPlanner.DailyEventSlug(target.Window.ObservationStart);
                if (!events.TryGetValue(eventSlug, out var predictionEvent))
                {
                    predictionEvent = PredictionEvent.Create(category.Id, eventSlug, "Почасовые рынки криптовалют",
                        "Автоматические часовые рынки BTC/USDT и ETH/USDT по окончательным свечам Binance Spot.", creationNow);
                    var dayStart = new DateTimeOffset(target.Window.ObservationStart.Year, target.Window.ObservationStart.Month,
                        target.Window.ObservationStart.Day, 0, 0, 0, TimeSpan.Zero);
                    predictionEvent.Update(predictionEvent.Title, predictionEvent.Description, null, dayStart, creationNow);
                    db.Events.Add(predictionEvent); events.Add(eventSlug, predictionEvent);
                }

                var displaySymbol = HourlyWindowPlanner.DisplaySymbol(target.Symbol);
                var duration = target.Window.ObservationEnd - target.Window.ObservationStart;
                var strike = candle.Open;
                var market = Market.Create(predictionEvent.Id, HourlyWindowPlanner.LiveMarketSlug(target.Symbol, target.Window.ObservationStart),
                    PriceDirectionMarketCopy.Title(displaySymbol, strike, duration),
                    PriceDirectionMarketCopy.Rules(displaySymbol, strike, duration),
                    MarketTemplate.PriceDirection, target.Window.MarketOpensAt, target.Window.ObservationEnd, creationNow,
                    target.Window.TradingClosesAt);
                if (string.Equals(referencePrices.Name, "mock", StringComparison.OrdinalIgnoreCase))
                    market.ConfigureMock(target.Symbol, "1h", target.Window.ObservationEnd, strike);
                else
                    market.ConfigureBinance(target.Symbol, "1h", target.Window.ObservationEnd, strike);
                var up = market.AddOutcome("up", "UP", 5_000, 0);
                var down = market.AddOutcome("down", "NOT_UP", 5_000, 1);
                market.Open(creationNow);
                db.Markets.Add(market);

                var collateralWallet = WalletAccount.CreateSystem(WalletAccountKind.MarketCollateral, $"Hourly collateral {market.Id}", creationNow);
                var collateral = MarketCollateral.Create(market.Id, collateralWallet.Id);
                db.WalletAccounts.Add(collateralWallet); db.MarketCollaterals.Add(collateral);
                if (settings.CompleteSets > 0)
                {
                    var collateralAtoms = checked(settings.CompleteSets * MarketConstants.PayoutAtoms);
                    marketMaker.Debit(collateralAtoms, creationNow); collateralWallet.Credit(collateralAtoms, creationNow); collateral.Split(settings.CompleteSets);
                    var journal = LedgerJournal.Create(LedgerJournalType.Split, target.Key, $"automation:split:{target.Key}", creationNow)
                        .Add(marketMaker.Id, LedgerBucket.Available, -collateralAtoms).Add(collateralWallet.Id, LedgerBucket.Collateral, collateralAtoms);
                    journal.EnsureBalanced(); db.LedgerJournals.Add(journal);
                    foreach (var outcome in new[] { up, down })
                    {
                        var position = Position.Create(marketMaker.Id, outcome.Id); position.Mint(settings.CompleteSets); db.Positions.Add(position);
                        db.PositionMovements.Add(PositionMovement.Create(outcome.Id, null, marketMaker.Id, PositionMovementType.Mint,
                            settings.CompleteSets, $"automation:split:{target.Key}", creationNow));
                    }
                }

                db.MarketMakerConfigs.Add(MarketMakerConfig.Create(market.Id, marketMaker.Id, creationNow));
                db.MarketMakerStates.Add(MarketMakerState.Create(market.Id, creationNow));
                var job = HourlyMarketJob.Create(target.Key, predictionEvent.Id, market.Id, target.Symbol,
                    target.Window.ObservationStart, target.Window.ObservationEnd, creationNow);
                job.MarkTrading(creationNow);
                db.HourlyMarketJobs.Add(job);
                db.OutboxMessages.Add(OutboxMessage.CreateMarket("market.created", market.Id, RealtimePayloadJson.Serialize(new
                {
                    MarketId = market.Id, AutomationKey = target.Key, Symbol = target.Symbol, StrikePrice = strike,
                    ObservationStart = target.Window.ObservationStart, ObservationEnd = target.Window.ObservationEnd,
                    TradingClosesAt = target.Window.TradingClosesAt, Status = market.Status.ToString()
                }), creationNow));
                created++;
            }

            if (!IsWithinCreationDeadline(window, settings.EffectiveCreationGrace, clock.GetUtcNow()))
            {
                if (transaction is not null) await transaction.RollbackAsync(CancellationToken.None);
                db.ChangeTracker.Clear();
                return 0;
            }
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null)
            {
                if (!IsWithinCreationDeadline(window, settings.EffectiveCreationGrace, clock.GetUtcNow()))
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    db.ChangeTracker.Clear();
                    return 0;
                }
                await transaction.CommitAsync(cancellationToken);
            }
            db.ChangeTracker.Clear();
            return created;
        }
        catch
        {
            if (transaction is not null) await transaction.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear(); throw;
        }
    }

    private static bool IsWithinCreationDeadline(
        HourlyObservationWindow window,
        TimeSpan creationGrace,
        DateTimeOffset now)
    {
        var utc = now.ToUniversalTime();
        var deadline = window.ObservationStart + creationGrace;
        if (deadline > window.TradingClosesAt) deadline = window.TradingClosesAt;
        return utc >= window.ObservationStart && utc < deadline;
    }

    private static bool IsLiveWindowContract(HourlyMarketJob job, Market market) =>
        market.Template == MarketTemplate.PriceDirection &&
        market.OpensAt == job.ObservationStart &&
        market.ClosesAt == job.ObservationEnd &&
        market.TradingClosesAt == HourlyWindowPlanner.TradingClosesAt(job.ObservationStart, job.ObservationEnd) &&
        market.ExpectedResolutionAt == job.ObservationEnd &&
        market.StrikePrice is > 0 &&
        market.SourceProvider is "binance" or "mock" &&
        market.SourceSymbol == job.Symbol &&
        market.SourceInterval == "1h";

    private static bool IsLegacyForwardContract(HourlyMarketJob job, Market market) =>
        market.Template == MarketTemplate.PriceDirection &&
        market.OpensAt == job.ObservationStart.AddHours(-1) &&
        market.ClosesAt == job.ObservationStart &&
        market.TradingClosesAt is null &&
        market.ExpectedResolutionAt == job.ObservationEnd &&
        market.StrikePrice is null &&
        market.SourceProvider is "binance" or "mock" &&
        market.SourceSymbol == job.Symbol &&
        market.SourceInterval == "1h";

    private async Task<WalletAccount?> LockFirstMarketMakerAsync(CancellationToken cancellationToken)
    {
        if (db.Database.IsNpgsql())
            return (await db.WalletAccounts.FromSqlRaw(
                    "SELECT * FROM wallet_accounts WHERE \"Kind\" = 'SystemMarketMaker' ORDER BY \"CreatedAt\", \"Id\" LIMIT 1 FOR UPDATE")
                .ToListAsync(cancellationToken)).SingleOrDefault();
        return await db.WalletAccounts.Where(x => x.Kind == WalletAccountKind.SystemMarketMaker)
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).FirstOrDefaultAsync(cancellationToken);
    }

    internal async Task<LifecyclePassResult> AdvanceLifecycleAsync(HourlyAutomationSettings settings, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().ToUniversalTime();
        var jobIds = await db.HourlyMarketJobs.AsNoTracking().Where(x => x.Status != HourlyMarketJobStatus.Completed &&
                (x.NextAttemptAt == null || x.NextAttemptAt <= now))
            .OrderBy(x => x.ObservationStart).Select(x => x.Id).Take(500).ToListAsync(cancellationToken);
        var opened = 0; var closed = 0; var completed = 0; var retried = 0; var failed = 0;
        foreach (var jobId in jobIds)
        {
            try
            {
                db.ChangeTracker.Clear();
                var job = await db.HourlyMarketJobs.SingleAsync(x => x.Id == jobId, cancellationToken);
                var market = await db.Markets.SingleAsync(x => x.Id == job.MarketId, cancellationToken);
                await db.Entry(market).Collection(x => x.Outcomes).LoadAsync(cancellationToken);
                if (market.Status is MarketStatus.Settled or MarketStatus.Cancelled)
                {
                    if (job.Status != HourlyMarketJobStatus.Completed) { job.MarkCompleted(now); await db.SaveChangesAsync(cancellationToken); completed++; }
                    continue;
                }
                if (market.Status is MarketStatus.Resolving or MarketStatus.Settling)
                {
                    if (job.Status != HourlyMarketJobStatus.Resolving)
                    {
                        var resolutionId = await db.MarketResolutions.Where(x => x.MarketId == market.Id).Select(x => x.Id).SingleAsync(cancellationToken);
                        job.MarkResolving(resolutionId, now, false); await db.SaveChangesAsync(cancellationToken);
                    }
                    continue;
                }
                if (market.Status == MarketStatus.Closed)
                {
                    if (job.Status != HourlyMarketJobStatus.AwaitingCandle) { job.MarkAwaitingCandle(now); await db.SaveChangesAsync(cancellationToken); }
                    continue;
                }
                if (market.Status is MarketStatus.Draft or MarketStatus.Scheduled)
                {
                    if (now >= market.ClosesAt)
                    {
                        market.CloseUnopened(now); job.MarkAwaitingCandle(now); AddLifecycleEvent(market, job, "close", now);
                        await db.SaveChangesAsync(cancellationToken); closed++;
                    }
                    else if (now >= market.OpensAt)
                    {
                        market.Open(now); job.MarkTrading(now); AddLifecycleEvent(market, job, "open", now);
                        await db.SaveChangesAsync(cancellationToken); opened++;
                    }
                    continue;
                }
                if (market.Status == MarketStatus.Closing ||
                    ((market.Status is MarketStatus.Open or MarketStatus.Suspended) && now >= market.ClosesAt))
                {
                    if (await CloseTradeableMarketAsync(job.Id, market.Id, now, cancellationToken)) closed++;
                    continue;
                }
                if (market.Status is MarketStatus.Open or MarketStatus.Suspended && now >= market.BettingClosesAt)
                {
                    await ExpireRestingOrdersAsync(market.Id, now, cancellationToken);
                    continue;
                }
                if (market.Status == MarketStatus.Open && job.Status != HourlyMarketJobStatus.Trading)
                {
                    job.MarkTrading(now); await db.SaveChangesAsync(cancellationToken);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failed++; retried++; logger.LogError(exception, "Hourly lifecycle failed for job {JobId}", jobId);
                await RecordOperationalErrorAsync(jobId, exception.Message, now.Add(settings.RetryDelay), now, cancellationToken);
            }
        }
        return new LifecyclePassResult(opened, closed, completed, retried, failed);
    }

    internal async Task<int> RetireUnopenedForwardMarketsAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var currentStart = HourlyWindowPlanner.UtcHourStart(now);
        var jobIds = await (from job in db.HourlyMarketJobs.AsNoTracking()
                            join market in db.Markets.AsNoTracking() on job.MarketId equals market.Id
                            where job.ObservationStart > currentStart &&
                                  (market.Status == MarketStatus.Draft || market.Status == MarketStatus.Scheduled)
                            select job.Id).Take(100).ToListAsync(cancellationToken);
        var retired = 0;
        foreach (var jobId in jobIds)
        {
            try
            {
                if (await TryRetireUnopenedForwardJobAsync(jobId, now, cancellationToken)) retired++;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "Hourly automation could not retire leftover forward job {JobId}", jobId);
                db.ChangeTracker.Clear();
            }
        }
        return retired;
    }

    private async Task<bool> TryRetireUnopenedForwardJobAsync(Guid jobId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        try
        {
            await PlatformSafetyGate.AcquireSharedAndEnsureOperationalAsync(db, cancellationToken);
            var job = db.Database.IsNpgsql()
                ? await db.HourlyMarketJobs
                    .FromSqlInterpolated($"SELECT * FROM hourly_market_jobs WHERE \"Id\" = {jobId} FOR UPDATE")
                    .SingleAsync(cancellationToken)
                : await db.HourlyMarketJobs.SingleAsync(x => x.Id == jobId, cancellationToken);
            await MarketTransactionLock.AcquireAsync(db, job.MarketId, cancellationToken);
            var market = await MarketTransactionLock.LoadMarketAsync(db, job.MarketId, cancellationToken)
                ?? throw new DomainException("Market was not found.");
            await db.Entry(market).Collection(x => x.Outcomes).LoadAsync(cancellationToken);
            if (market.Status is not (MarketStatus.Draft or MarketStatus.Scheduled) ||
                job.ObservationStart <= HourlyWindowPlanner.UtcHourStart(now))
            {
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return false;
            }
            if (!IsLegacyForwardContract(job, market))
            {
                logger.LogWarning(
                    "Hourly automation left forward job {JobId} untouched because its contract shape is neither the known legacy schema nor safe to rewrite",
                    job.Id);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return false;
            }
            if (await db.Orders.AsNoTracking().AnyAsync(x => x.MarketId == market.Id &&
                    (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled), cancellationToken))
            {
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return false;
            }
            if (await db.Fills.AsNoTracking().AnyAsync(x => x.MarketId == market.Id, cancellationToken) ||
                await db.MarketResolutions.AsNoTracking().AnyAsync(x => x.MarketId == market.Id, cancellationToken) ||
                await db.ReferenceCandles.AsNoTracking().AnyAsync(x => x.MarketId == market.Id, cancellationToken) ||
                await db.Set<MarketDispute>().AsNoTracking().AnyAsync(x => x.MarketId == market.Id, cancellationToken) ||
                await db.Set<ResolutionIncident>().AsNoTracking().AnyAsync(x => x.MarketId == market.Id, cancellationToken))
            {
                logger.LogWarning(
                    "Hourly automation preserved legacy forward job {JobId} because user or resolution economics already exist",
                    job.Id);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return false;
            }
            if (!await TryUnwindUnopenedInventoryAsync(market, now, cancellationToken))
            {
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return false;
            }
            market.AbandonUnopened(now);
            job.MarkCompleted(now);
            db.OutboxMessages.Add(OutboxMessage.CreateMarket("market.lifecycle-changed", market.Id, RealtimePayloadJson.Serialize(new
            {
                MarketId = market.Id, Status = market.Status.ToString(), Action = "abandon-legacy-forward", Automated = true, job.AutomationKey
            }), now));
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return true;
        }
        catch
        {
            if (transaction is not null) await transaction.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
            throw;
        }
    }

    private async Task<bool> TryUnwindUnopenedInventoryAsync(Market market, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var outcomeIds = market.Outcomes.Select(x => x.Id).ToArray();
        var positions = await db.Positions.Where(x => outcomeIds.Contains(x.OutcomeId)).ToListAsync(cancellationToken);
        if (positions.Any(position => position.ReservedQuantity != 0)) return false;
        var collateral = await db.MarketCollaterals.SingleOrDefaultAsync(x => x.MarketId == market.Id, cancellationToken);
        if (collateral is null || collateral.OutstandingSets == 0)
            return positions.All(position => position.Quantity == 0);

        var config = await db.MarketMakerConfigs.SingleOrDefaultAsync(x => x.MarketId == market.Id, cancellationToken);
        if (config is null) return false;
        var wallets = await LockWalletsAsync([config.SystemAccountId, collateral.AccountId], cancellationToken);
        var marketMaker = wallets.SingleOrDefault(x => x.Id == config.SystemAccountId);
        var collateralWallet = wallets.SingleOrDefault(x => x.Id == collateral.AccountId);
        if (marketMaker is null || collateralWallet is null) return false;
        if (positions.Any(position => position.AccountId != marketMaker.Id && position.Quantity != 0)) return false;
        foreach (var outcome in market.Outcomes)
        {
            var supply = positions.Where(position => position.OutcomeId == outcome.Id).Sum(position => position.Quantity);
            if (supply != collateral.OutstandingSets) return false;
        }

        var quantity = collateral.OutstandingSets;
        var atoms = collateral.LockedAtoms;
        foreach (var position in positions.Where(position => position.AccountId == marketMaker.Id && position.Quantity > 0))
        {
            var burned = position.Quantity;
            position.Burn(burned);
            db.PositionMovements.Add(PositionMovement.Create(position.OutcomeId, position.AccountId, null,
                PositionMovementType.Merge, burned, $"automation:merge:{market.Id}", now));
        }
        collateral.Merge(quantity);
        collateralWallet.Debit(atoms, now);
        marketMaker.Credit(atoms, now);
        var journal = LedgerJournal.Create(LedgerJournalType.Merge, $"automation:merge:{market.Id}", $"automation:merge:{market.Id}", now)
            .Add(collateralWallet.Id, LedgerBucket.Collateral, -atoms)
            .Add(marketMaker.Id, LedgerBucket.Available, atoms);
        journal.EnsureBalanced();
        db.LedgerJournals.Add(journal);
        return true;
    }

    private async Task<IReadOnlyList<WalletAccount>> LockWalletsAsync(
        IEnumerable<Guid> walletIds,
        CancellationToken cancellationToken)
    {
        var ids = walletIds.Distinct().OrderBy(x => x).ToArray();
        if (!db.Database.IsNpgsql())
            return await db.WalletAccounts.Where(x => ids.Contains(x.Id)).ToListAsync(cancellationToken);

        var wallets = new List<WalletAccount>(ids.Length);
        foreach (var walletId in ids)
        {
            var wallet = await db.WalletAccounts
                .FromSqlInterpolated($"SELECT * FROM wallet_accounts WHERE \"Id\" = {walletId} FOR UPDATE")
                .SingleOrDefaultAsync(cancellationToken);
            if (wallet is not null) wallets.Add(wallet);
        }
        return wallets;
    }

    private async Task ExpireRestingOrdersAsync(Guid marketId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        await MarketTransactionLock.AcquireAsync(db, marketId, cancellationToken);
        var market = await MarketTransactionLock.LoadMarketAsync(db, marketId, cancellationToken)
            ?? throw new DomainException("Market was not found.");
        if (market.Status is MarketStatus.Open or MarketStatus.Suspended && now >= market.BettingClosesAt && now < market.ClosesAt)
            market.EndBetting(now);
        var orders = await db.Orders.AsNoTracking().Where(x => x.MarketId == marketId &&
            (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled)).Select(x => new { x.Id, x.AccountId }).ToListAsync(cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);

        foreach (var order in orders) await orderCommands.ExpireAsync(order.AccountId, order.Id, cancellationToken);
    }

    private async Task<bool> CloseTradeableMarketAsync(Guid jobId, Guid marketId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        await MarketTransactionLock.AcquireAsync(db, marketId, cancellationToken);
        var market = await MarketTransactionLock.LoadMarketAsync(db, marketId, cancellationToken)
            ?? throw new DomainException("Market was not found.");
        if (market.Status is MarketStatus.Open or MarketStatus.Suspended)
        {
            market.BeginClosing(now); await db.SaveChangesAsync(cancellationToken);
        }
        var orders = await db.Orders.AsNoTracking().Where(x => x.MarketId == marketId &&
            (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled)).Select(x => new { x.Id, x.AccountId }).ToListAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);

        foreach (var order in orders) await orderCommands.ExpireAsync(order.AccountId, order.Id, cancellationToken);
        db.ChangeTracker.Clear();
        await using var closeTransaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        await MarketTransactionLock.AcquireAsync(db, marketId, cancellationToken);
        market = await MarketTransactionLock.LoadMarketAsync(db, marketId, cancellationToken)
            ?? throw new DomainException("Market was not found.");
        var job = await db.HourlyMarketJobs.SingleAsync(x => x.Id == jobId, cancellationToken);
        if (market.Status != MarketStatus.Closing)
        {
            if (closeTransaction is not null) await closeTransaction.CommitAsync(cancellationToken);
            return market.Status == MarketStatus.Closed;
        }
        if (await db.Orders.AsNoTracking().AnyAsync(x => x.MarketId == marketId &&
                (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled), cancellationToken))
        {
            if (closeTransaction is not null) await closeTransaction.CommitAsync(cancellationToken);
            return false;
        }
        market.CompleteClosing(now); job.MarkAwaitingCandle(now); AddLifecycleEvent(market, job, "close", now);
        await db.SaveChangesAsync(cancellationToken);
        if (closeTransaction is not null) await closeTransaction.CommitAsync(cancellationToken);
        return true;
    }

    private async Task<ResolutionPassResult> ResolveDueMarketsAsync(HourlyAutomationSettings settings, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().ToUniversalTime();
        var dueBefore = now.Subtract(settings.CandleGrace);
        var jobs = await db.HourlyMarketJobs.AsNoTracking().Where(x => x.Status == HourlyMarketJobStatus.AwaitingCandle &&
                x.ObservationEnd <= dueBefore && (x.NextAttemptAt == null || x.NextAttemptAt <= now))
            .OrderBy(x => x.ObservationEnd).Take(100).Select(x => new { x.Id, x.Symbol, x.ObservationStart, x.ObservationEnd, x.Attempts })
            .ToListAsync(cancellationToken);
        if (jobs.Count == 0) return new ResolutionPassResult(0, 0, 0);
        var adminId = await db.Users.AsNoTracking().Where(x => x.Role == UserRole.Admin && !x.IsBlocked)
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(cancellationToken);
        var resolved = 0; var retried = 0; var failed = 0;
        foreach (var job in jobs)
        {
            try
            {
                if (!adminId.HasValue)
                {
                    await ScheduleResolutionRetryAsync(job.Id, "A seeded, active admin actor is required for automated resolution.", settings, now, cancellationToken);
                    retried++; failed++; continue;
                }

                ReferencePriceFetchResult fetch;
                try { fetch = await referencePrices.FetchHourlyAsync(job.Symbol, job.ObservationStart, job.ObservationEnd, cancellationToken); }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    fetch = ReferencePriceFetchResult.Retryable($"{referencePrices.Name} provider failed: {exception.Message}");
                }

                if (!fetch.IsAvailable)
                {
                    await ScheduleResolutionRetryAsync(job.Id, fetch.RetryableError ?? "Exact reference candle is unavailable.", settings, now, cancellationToken);
                    retried++; continue;
                }

                var outcome = await PersistResolutionAsync(job.Id, adminId.Value, fetch.Candle!, settings, now, cancellationToken);
                if (outcome == PersistResolutionOutcome.Created) resolved++;
                else if (outcome == PersistResolutionOutcome.Retry) retried++;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failed++; retried++; logger.LogError(exception, "Hourly resolution failed for job {JobId}", job.Id);
                await ScheduleResolutionRetryAsync(job.Id, exception.Message, settings, now, cancellationToken);
            }
        }
        return new ResolutionPassResult(resolved, retried, failed);
    }

    internal async Task<PersistResolutionOutcome> PersistResolutionAsync(Guid jobId, Guid adminId, ReferenceCandleData candle,
        HourlyAutomationSettings settings, DateTimeOffset now, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        try
        {
            HourlyMarketJob job;
            Market market;
            if (db.Database.IsNpgsql())
            {
                job = await db.HourlyMarketJobs.FromSqlInterpolated($"SELECT * FROM hourly_market_jobs WHERE \"Id\" = {jobId} FOR UPDATE")
                    .SingleAsync(cancellationToken);
                market = await db.Markets.FromSqlInterpolated($"SELECT * FROM markets WHERE \"Id\" = {job.MarketId} FOR UPDATE")
                    .SingleAsync(cancellationToken);
            }
            else
            {
                job = await db.HourlyMarketJobs.SingleAsync(x => x.Id == jobId, cancellationToken);
                market = await db.Markets.SingleAsync(x => x.Id == job.MarketId, cancellationToken);
            }
            if (job.Status is HourlyMarketJobStatus.Resolving or HourlyMarketJobStatus.Completed)
            {
                if (transaction is not null) await transaction.CommitAsync(cancellationToken); return PersistResolutionOutcome.AlreadyDone;
            }
            var existingResolution = await db.MarketResolutions.SingleOrDefaultAsync(x => x.MarketId == market.Id, cancellationToken);
            if (existingResolution is not null)
            {
                if (existingResolution.Status == ResolutionStatus.Confirmed)
                {
                    if (market.Status == MarketStatus.Closed) market.BeginResolving(now);
                    job.MarkResolving(existingResolution.Id, now, false); await db.SaveChangesAsync(cancellationToken);
                    if (transaction is not null) await transaction.CommitAsync(cancellationToken); return PersistResolutionOutcome.AlreadyDone;
                }
                job.ScheduleRetry("An existing proposed resolution requires administrator review.", now.Add(settings.RetryDelay), now);
                await db.SaveChangesAsync(cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken); return PersistResolutionOutcome.Retry;
            }
            if (market.Status != MarketStatus.Closed)
            {
                job.RecordOperationalError($"Market status {market.Status} is not ready for resolution.", now.Add(settings.RetryDelay), now);
                await db.SaveChangesAsync(cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken); return PersistResolutionOutcome.Retry;
            }
            if (!await db.Users.AnyAsync(x => x.Id == adminId && x.Role == UserRole.Admin && !x.IsBlocked, cancellationToken))
            {
                job.ScheduleRetry("The configured automation actor is no longer an active administrator.", now.Add(settings.RetryDelay), now);
                await db.SaveChangesAsync(cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken); return PersistResolutionOutcome.Retry;
            }

            var outcomes = await db.Outcomes.Where(x => x.MarketId == market.Id).OrderBy(x => x.SortOrder).ToListAsync(cancellationToken);
            if (outcomes.Count != 2 || outcomes.All(x => x.Slug != "up") || outcomes.All(x => x.Slug != "down"))
                throw new DomainException("Automated hourly market does not have the required Up/Down outcomes.");

            if (candle.Symbol != job.Symbol || candle.WindowStart != job.ObservationStart || candle.WindowEnd != job.ObservationEnd)
                throw new DomainException("Reference provider returned a candle outside the job's exact window.");
            var method = ValidateResolutionProviderIdentity(market.SourceProvider, referencePrices.Name, candle.Provider);
            if (string.IsNullOrWhiteSpace(candle.SourceUrl) || string.IsNullOrWhiteSpace(candle.VerificationSourceUrl))
                throw new DomainException("Automated resolution requires two matching reference-price confirmations.");
            var strikePrice = market.StrikePrice ?? candle.Open;
            var decision = HourlyCandleResolver.Decide(strikePrice, candle.Close);
            var evidenceJson = JsonSerializer.Serialize(new
            {
                Provider = candle.Provider, candle.Symbol, candle.WindowStart, candle.WindowEnd,
                candle.Low, candle.High, candle.Open, candle.Close, candle.Volume,
                StrikePrice = strikePrice, FinalPrice = candle.Close,
                PrimarySourceUrl = candle.SourceUrl, candle.VerificationSourceUrl, Confirmations = 2,
                Decision = decision.ToString(), EqualPricesResolveTo = "NOT_UP",
                RetrievedAt = now, AutomationKey = job.AutomationKey
            });
            var sourceUrl = candle.SourceUrl;
            if (!await db.ReferenceCandles.AnyAsync(x => x.JobId == job.Id, cancellationToken))
                db.ReferenceCandles.Add(ReferenceCandle.Create(job.Id, market.Id, candle.Provider, candle.Symbol, candle.WindowStart,
                    candle.WindowEnd, candle.Low, candle.High, candle.Open, candle.Close, candle.Volume, evidenceJson, sourceUrl, now));

            var winner = decision == HourlyCandleDecision.Up
                ? outcomes.Single(x => x.Slug == "up")
                : outcomes.Single(x => x.Slug == "down");
            var resolution = MarketResolution.Propose(market.Id, method, winner.Id, adminId, evidenceJson, sourceUrl, now);
            foreach (var outcome in outcomes)
            {
                var payout = outcome.Id == winner.Id ? MarketConstants.PayoutAtoms : 0;
                resolution.AddPayout(outcome.Id, payout);
            }
            resolution.Confirm(now); market.BeginResolving(now); db.MarketResolutions.Add(resolution);
            job.MarkResolving(resolution.Id, now, true);
            db.OutboxMessages.Add(OutboxMessage.CreateMarket("market.resolution-confirmed", market.Id, RealtimePayloadJson.Serialize(new
            {
                MarketId = market.Id, ResolutionId = resolution.Id, Automated = true, Decision = decision.ToString(),
                StrikePrice = strikePrice, FinalPrice = candle.Close,
                Status = market.Status.ToString(), AutomationKey = job.AutomationKey
            }), now));
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return PersistResolutionOutcome.Created;
        }
        catch
        {
            if (transaction is not null) await transaction.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear(); throw;
        }
    }

    private async Task ScheduleResolutionRetryAsync(Guid jobId, string error, HourlyAutomationSettings settings,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear(); var job = await db.HourlyMarketJobs.SingleOrDefaultAsync(x => x.Id == jobId, cancellationToken);
        if (job is null || job.Status is HourlyMarketJobStatus.Resolving or HourlyMarketJobStatus.Completed) return;
        job.ScheduleRetry(error, now.Add(settings.RetryDelay), now); await db.SaveChangesAsync(cancellationToken);
    }

    internal static ResolutionMethod ValidateResolutionProviderIdentity(
        string? marketSourceProvider,
        string configuredProvider,
        string candleProvider)
    {
        var marketIdentity = marketSourceProvider?.Trim().ToLowerInvariant();
        var configuredIdentity = configuredProvider?.Trim().ToLowerInvariant();
        var candleIdentity = candleProvider?.Trim().ToLowerInvariant();
        if (marketIdentity is not ("binance" or "mock") ||
            !string.Equals(configuredIdentity, marketIdentity, StringComparison.Ordinal) ||
            !string.Equals(candleIdentity, marketIdentity, StringComparison.Ordinal))
        {
            throw new DomainException(
                "Reference provider identity must exactly match the market source; mock data is valid only for an explicitly mock market.");
        }

        return marketIdentity == "binance" ? ResolutionMethod.BinanceSpotKline : ResolutionMethod.MockKline;
    }

    private async Task RecordOperationalErrorAsync(Guid jobId, string error, DateTimeOffset nextAttemptAt,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear(); var job = await db.HourlyMarketJobs.SingleOrDefaultAsync(x => x.Id == jobId, cancellationToken);
        if (job is null || job.Status is HourlyMarketJobStatus.Resolving or HourlyMarketJobStatus.Completed) return;
        job.RecordOperationalError(error, nextAttemptAt, now); await db.SaveChangesAsync(cancellationToken);
    }

    private void AddLifecycleEvent(Market market, HourlyMarketJob job, string action, DateTimeOffset now) =>
        db.OutboxMessages.Add(OutboxMessage.CreateMarket("market.lifecycle-changed", market.Id, RealtimePayloadJson.Serialize(new
        { MarketId = market.Id, Status = market.Status.ToString(), Action = action, Automated = true, job.AutomationKey }), now));

    private async Task<bool> TryAcquireCycleLocksAsync(string cycleLockName, CancellationToken cancellationToken)
    {
        await db.Database.OpenConnectionAsync(cancellationToken);
        if (!await TryAdvisoryLockAsync(cycleLockName, shared: false, cancellationToken))
            return false;
        if (await TryAdvisoryLockAsync(LegacyCompatibilityLockName, shared: true, cancellationToken))
            return true;

        await UnlockAdvisoryLockAsync(cycleLockName, shared: false, CancellationToken.None);
        return false;
    }

    private async Task ReleaseCycleLocksAsync(string cycleLockName, CancellationToken cancellationToken)
    {
        try
        {
            await UnlockAdvisoryLockAsync(LegacyCompatibilityLockName, shared: true, cancellationToken);
            await UnlockAdvisoryLockAsync(cycleLockName, shared: false, cancellationToken);
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }

    private async Task<bool> TryAdvisoryLockAsync(string lockName, bool shared, CancellationToken cancellationToken)
    {
        await using var command = ((NpgsqlConnection)db.Database.GetDbConnection()).CreateCommand();
        command.CommandText = shared
            ? "SELECT pg_try_advisory_lock_shared(hashtextextended(@lock_name, 0))"
            : "SELECT pg_try_advisory_lock(hashtextextended(@lock_name, 0))";
        command.Parameters.AddWithValue("lock_name", lockName);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken) ?? false);
    }

    private async Task UnlockAdvisoryLockAsync(string lockName, bool shared, CancellationToken cancellationToken)
    {
        await using var command = ((NpgsqlConnection)db.Database.GetDbConnection()).CreateCommand();
        command.CommandText = shared
            ? "SELECT pg_advisory_unlock_shared(hashtextextended(@lock_name, 0))"
            : "SELECT pg_advisory_unlock(hashtextextended(@lock_name, 0))";
        command.Parameters.AddWithValue("lock_name", lockName);
        await command.ExecuteScalarAsync(cancellationToken);
    }

    internal sealed record LifecyclePassResult(int Opened, int Closed, int Completed, int Retried, int Failed);
    private sealed record ResolutionPassResult(int Resolved, int Retried, int Failed);
    internal enum PersistResolutionOutcome { Created, Retry, AlreadyDone }
}

internal sealed record HourlyAutomationSettings(
    bool Enabled,
    string[] Symbols,
    int ForwardWindows,
    long CompleteSets,
    TimeSpan CandleGrace,
    TimeSpan RetryDelay,
    TimeSpan CreationGrace = default)
{
    public TimeSpan EffectiveCreationGrace =>
        CreationGrace > TimeSpan.Zero ? CreationGrace : HourlyWindowPlanner.DefaultCreationGrace;

    public static HourlyAutomationSettings Read(IConfiguration configuration)
    {
        var symbols = configuration.GetSection("HourlyAutomation:Symbols").Get<string[]>() ?? ["BTC-USDT", "ETH-USDT"];
        symbols = symbols.Select(HourlyWindowPlanner.NormalizeProductId).Distinct(StringComparer.Ordinal).ToArray();
        if (symbols.Length == 0 || symbols.Any(x => x is not ("BTC-USDT" or "ETH-USDT")))
            throw new DomainException("Hourly automation supports only BTC-USDT and ETH-USDT.");
        return new HourlyAutomationSettings(
            configuration.GetValue("HourlyAutomation:Enabled", true),
            symbols,
            Math.Clamp(configuration.GetValue("HourlyAutomation:ForwardWindows", 4), 1, 24),
            Math.Clamp(configuration.GetValue<long>("HourlyAutomation:CompleteSets", 0), 0, 10_000),
            TimeSpan.FromMinutes(Math.Clamp(configuration.GetValue("HourlyAutomation:CandleGraceMinutes", 3), 0, 30)),
            TimeSpan.FromMinutes(Math.Clamp(configuration.GetValue("HourlyAutomation:RetryMinutes", 2), 1, 30)),
            TimeSpan.FromSeconds(Math.Clamp(configuration.GetValue("HourlyAutomation:CreationGraceSeconds", 180), 30, 300)));
    }
}
