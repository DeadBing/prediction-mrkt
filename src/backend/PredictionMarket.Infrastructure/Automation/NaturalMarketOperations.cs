using System.Data;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Automation;

/// <summary>
/// Lifecycle and provisioning steps both natural families share. Everything here is written for a market whose
/// siblings resolve independently, so a single market may advance on its own without splitting a group.
/// </summary>
internal static class NaturalMarketOperations
{
    /// <summary>
    /// Ensures the Natural category exists. Automation owns it because a family must be able to publish its first
    /// market without an operator pre-creating a row.
    /// </summary>
    public static async Task<Category> EnsureCategoryAsync(PredictionMarketDbContext db, CancellationToken cancellationToken)
    {
        var category = await db.Categories.SingleOrDefaultAsync(x => x.Slug == NaturalMarketCopy.CategorySlug, cancellationToken);
        if (category is not null) return category;
        category = Category.Create(NaturalMarketCopy.CategorySlug, NaturalMarketCopy.CategoryTitleRu);
        category.Update(NaturalMarketCopy.CategoryTitleRu, 2, true);
        db.Categories.Add(category);
        return category;
    }

    /// <summary>
    /// Adds the collateral wallet and market-maker rows a published market needs. The market-maker configuration is
    /// created disabled, exactly like every other automated family; the launch product runs no system maker.
    /// </summary>
    public static void AddMarketInfrastructure(
        PredictionMarketDbContext db,
        Market market,
        Guid marketMakerAccountId,
        string collateralLabel,
        DateTimeOffset now)
    {
        var collateralWallet = WalletAccount.CreateSystem(WalletAccountKind.MarketCollateral, collateralLabel, now);
        db.WalletAccounts.Add(collateralWallet);
        db.MarketCollaterals.Add(MarketCollateral.Create(market.Id, collateralWallet.Id));
        db.MarketMakerConfigs.Add(MarketMakerConfig.Create(market.Id, marketMakerAccountId, now));
        db.MarketMakerStates.Add(MarketMakerState.Create(market.Id, now));
    }

    public static async Task<WalletAccount?> LockFirstMarketMakerAsync(
        PredictionMarketDbContext db,
        CancellationToken cancellationToken)
    {
        if (db.Database.IsNpgsql())
            return (await db.WalletAccounts.FromSqlRaw(
                    "SELECT * FROM wallet_accounts WHERE \"Kind\" = 'SystemMarketMaker' ORDER BY \"CreatedAt\", \"Id\" LIMIT 1 FOR UPDATE")
                .ToListAsync(cancellationToken)).SingleOrDefault();
        return await db.WalletAccounts.Where(x => x.Kind == WalletAccountKind.SystemMarketMaker)
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).FirstOrDefaultAsync(cancellationToken);
    }

    public static Task<Guid?> FindAutomationAdminAsync(PredictionMarketDbContext db, CancellationToken cancellationToken) =>
        db.Users.AsNoTracking().Where(x => x.Role == UserRole.Admin && !x.IsBlocked)
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(cancellationToken);

    public static async Task CloseCycleConnectionAsync(PredictionMarketDbContext db)
    {
        if (db.Database.IsRelational()) await db.Database.CloseConnectionAsync();
    }

    /// <summary>
    /// Stops order acceptance at the betting boundary and releases every resting order.
    /// <para>
    /// Weather markets observe the whole target day after betting has closed, so leaving resting orders in place would
    /// hold participant reservations for more than a day with no possible match.
    /// </para>
    /// </summary>
    public static async Task<int> EndBettingAsync(
        PredictionMarketDbContext db,
        IOrderCommandService orderCommands,
        Guid marketId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        List<OrderReference> orders;
        await using (var transaction = db.Database.IsRelational()
                         ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
                         : null)
        {
            try
            {
                await MarketTransactionLock.AcquireAsync(db, marketId, cancellationToken);
                var market = await MarketTransactionLock.LoadMarketAsync(db, marketId, cancellationToken)
                             ?? throw new DomainException("A natural market was not found.");
                if (market.Status is MarketStatus.Open or MarketStatus.Suspended && now >= market.BettingClosesAt &&
                    now < market.ClosesAt)
                    market.EndBetting(now);
                orders = await LoadActiveOrdersAsync(db, marketId, cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            }
            catch
            {
                if (transaction is not null) await transaction.RollbackAsync(CancellationToken.None);
                db.ChangeTracker.Clear();
                throw;
            }
        }

        var expired = 0;
        foreach (var order in orders)
            if ((await orderCommands.ExpireAsync(order.AccountId, order.Id, cancellationToken))?.Status == OrderStatus.Expired)
                expired++;
        return expired;
    }

    /// <summary>
    /// Staged close of one natural market: stop acceptance, expire every remainder outside the lock, then complete the
    /// close only after re-checking under the lock that no active order remains.
    /// </summary>
    public static async Task<bool> CloseTradeableMarketAsync(
        PredictionMarketDbContext db,
        IOrderCommandService orderCommands,
        Guid marketId,
        string automationKey,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        List<OrderReference> orders;
        await using (var transaction = db.Database.IsRelational()
                         ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
                         : null)
        {
            try
            {
                await MarketTransactionLock.AcquireAsync(db, marketId, cancellationToken);
                var market = await MarketTransactionLock.LoadMarketAsync(db, marketId, cancellationToken)
                             ?? throw new DomainException("A natural market was not found.");
                if (now < market.ClosesAt) throw new DomainException("A natural market must be due before it can close.");
                if (market.Status is MarketStatus.Open or MarketStatus.Suspended) market.BeginClosing(now);
                else if (market.Status is not (MarketStatus.Closing or MarketStatus.Closed))
                {
                    if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                    return false;
                }

                orders = await LoadActiveOrdersAsync(db, marketId, cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            }
            catch
            {
                if (transaction is not null) await transaction.RollbackAsync(CancellationToken.None);
                db.ChangeTracker.Clear();
                throw;
            }
        }

        foreach (var order in orders) await orderCommands.ExpireAsync(order.AccountId, order.Id, cancellationToken);

        db.ChangeTracker.Clear();
        await using var closeTransaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        try
        {
            await MarketTransactionLock.AcquireAsync(db, marketId, cancellationToken);
            var market = await MarketTransactionLock.LoadMarketAsync(db, marketId, cancellationToken)
                         ?? throw new DomainException("A natural market was not found.");
            if (market.Status != MarketStatus.Closing)
            {
                if (closeTransaction is not null) await closeTransaction.CommitAsync(cancellationToken);
                return market.Status == MarketStatus.Closed;
            }

            if (await db.Orders.AsNoTracking().AnyAsync(order => order.MarketId == marketId &&
                    (order.Status == OrderStatus.Open || order.Status == OrderStatus.PartiallyFilled), cancellationToken))
                throw new DomainException("Active orders remain after natural-market expiration.");

            market.CompleteClosing(now);
            db.OutboxMessages.Add(OutboxMessage.CreateMarket("market.lifecycle-changed", market.Id,
                RealtimePayloadJson.Serialize(new
                {
                    MarketId = market.Id,
                    Status = market.Status.ToString(),
                    Action = "close",
                    Automated = true,
                    AutomationKey = automationKey
                }), now));
            await db.SaveChangesAsync(cancellationToken);
            if (closeTransaction is not null) await closeTransaction.CommitAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return true;
        }
        catch
        {
            if (closeTransaction is not null) await closeTransaction.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
            throw;
        }
    }

    private static async Task<List<OrderReference>> LoadActiveOrdersAsync(
        PredictionMarketDbContext db,
        Guid marketId,
        CancellationToken cancellationToken) => await db.Orders.AsNoTracking()
        .Where(order => order.MarketId == marketId &&
            (order.Status == OrderStatus.Open || order.Status == OrderStatus.PartiallyFilled))
        .OrderBy(order => order.BookSequence).ThenBy(order => order.Id)
        .Select(order => new OrderReference(order.Id, order.AccountId))
        .ToListAsync(cancellationToken);

    internal sealed record OrderReference(Guid Id, Guid AccountId);
}

/// <summary>
/// Runtime configuration of the earthquake family. Disabled by default: the automation writes
/// <see cref="MarketTemplate"/> and <see cref="ResolutionMethod"/> values an older binary cannot deserialise, so it
/// must only be switched on once every instance is upgraded.
/// </summary>
internal sealed record NaturalEarthquakeSettings(
    bool Enabled,
    decimal MinimumMagnitude,
    int HistoryMonths,
    TimeSpan CreationGrace,
    TimeSpan FinalSettlementDelay,
    TimeSpan RetryDelay,
    TimeSpan StallAfter,
    TimeSpan OpenWindowRefresh,
    int MaximumWindowsPerCycle,
    int MaximumOccurrencesPerCycle,
    bool AllowFallbackThresholds,
    int FallbackMagnitude,
    int FallbackCount)
{
    public static NaturalEarthquakeSettings Read(IConfiguration configuration)
    {
        var enabled = configuration.GetValue("NaturalEarthquake:Enabled", false);
        var minimumMagnitude = ReadDecimal(configuration["NaturalEarthquake:MinimumMagnitude"],
            NaturalEarthquakePlanner.DefaultMinimumMagnitude);
        if (minimumMagnitude is < 0m or > 9m)
            throw new InvalidOperationException("NaturalEarthquake:MinimumMagnitude must be between 0 and 9.");
        var historyMonths = Math.Clamp(configuration.GetValue("NaturalEarthquake:HistoryMonths",
            NaturalEarthquakePlanner.DefaultHistoryMonths), 6, 120);
        var creationGrace = TimeSpan.FromMinutes(Math.Clamp(
            configuration.GetValue("NaturalEarthquake:CreationGraceMinutes", 360), 5, 4_320));
        var finalSettlementDelay = TimeSpan.FromMinutes(Math.Clamp(
            configuration.GetValue("NaturalEarthquake:FinalSettlementDelayMinutes", 720), 0, 20_160));
        var retryDelay = TimeSpan.FromSeconds(Math.Clamp(configuration.GetValue("NaturalEarthquake:RetrySeconds", 300), 5, 86_400));
        var stallAfter = TimeSpan.FromMinutes(Math.Clamp(
            configuration.GetValue("NaturalEarthquake:StallAfterMinutes", 2_880), 10, 40_320));
        var openWindowRefresh = TimeSpan.FromSeconds(Math.Clamp(
            configuration.GetValue("NaturalEarthquake:OpenWindowRefreshSeconds", 3_600), 60, 86_400));
        var maximumWindows = Math.Clamp(configuration.GetValue("NaturalEarthquake:MaxWindowsPerCycle", 6), 1, 60);
        var maximumOccurrences = Math.Clamp(configuration.GetValue("NaturalEarthquake:MaxOccurrencesPerCycle", 100), 1, 500);
        var allowFallback = configuration.GetValue("NaturalEarthquake:AllowFallbackThresholds", false);
        var fallbackMagnitude = Math.Clamp(configuration.GetValue("NaturalEarthquake:FallbackMagnitude", 5), 1, 12);
        var fallbackCount = Math.Clamp(configuration.GetValue("NaturalEarthquake:FallbackCount", 5), 1, 100_000);
        return new NaturalEarthquakeSettings(enabled, minimumMagnitude, historyMonths, creationGrace, finalSettlementDelay,
            retryDelay, stallAfter, openWindowRefresh, maximumWindows, maximumOccurrences, allowFallback,
            fallbackMagnitude, fallbackCount);
    }

    private static decimal ReadDecimal(string? raw, decimal fallback)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        if (!decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            throw new InvalidOperationException("NaturalEarthquake decimal settings must be plain invariant decimals.");
        return value;
    }
}

/// <summary>Runtime configuration of the weather family. Disabled by default for the same rolling-deploy reason.</summary>
internal sealed record NaturalWeatherSettings(
    bool Enabled,
    TimeOnly CreationTimeLocal,
    TimeSpan BettingCloseBuffer,
    TimeSpan SettlementDelay,
    TimeSpan SettlementRetryInterval,
    int SettlementMaximumRetries,
    TimeSpan MinimumLead,
    int MinimumEnsembleMembers,
    string EnsembleModel,
    string CellSelection,
    int MaximumCitiesPerCycle,
    int MaximumOccurrencesPerCycle)
{
    public static NaturalWeatherSettings Read(IConfiguration configuration)
    {
        var enabled = configuration.GetValue("NaturalWeather:Enabled", false);
        var creationTime = ReadTime(configuration["NaturalWeather:MarketCreationTimeLocal"],
            NaturalWeatherPlanner.DefaultCreationTimeLocal);
        var bettingCloseBuffer = TimeSpan.FromMinutes(Math.Clamp(
            configuration.GetValue("NaturalWeather:BettingCloseBufferMinutes", 5), 0, 720));
        var settlementDelay = TimeSpan.FromMinutes(Math.Clamp(
            configuration.GetValue("NaturalWeather:SettlementDelayMinutes", 360), 30, 4_320));
        var settlementRetry = TimeSpan.FromMinutes(Math.Clamp(
            configuration.GetValue("NaturalWeather:SettlementRetryMinutes", 60), 1, 1_440));
        var settlementMaximumRetries = Math.Clamp(
            configuration.GetValue("NaturalWeather:SettlementMaxRetries", NaturalWeatherPlanner.DefaultSettlementMaximumRetries),
            1, 500);
        // Provisioning failures do not schedule a retry: no occurrence row exists yet, so the cycle interval is the
        // retry. Only settlement has a persisted retry budget, and it uses SettlementRetryInterval.
        var minimumLead = TimeSpan.FromMinutes(Math.Clamp(configuration.GetValue("NaturalWeather:MinimumLeadMinutes", 15), 1, 1_440));
        var minimumMembers = Math.Clamp(
            configuration.GetValue("NaturalWeather:MinimumEnsembleMembers", NaturalWeatherPlanner.DefaultMinimumEnsembleMembers),
            1, 100);
        var ensembleModel = Normalize(configuration["NaturalWeather:EnsembleModel"], NaturalWeatherPlanner.DefaultEnsembleModel,
            "NaturalWeather:EnsembleModel");
        var cellSelection = Normalize(configuration["NaturalWeather:CellSelection"], NaturalWeatherPlanner.DefaultCellSelection,
            "NaturalWeather:CellSelection");
        if (cellSelection is not ("land" or "sea" or "nearest"))
            throw new InvalidOperationException("NaturalWeather:CellSelection must be land, sea or nearest.");
        var maximumCities = Math.Clamp(configuration.GetValue("NaturalWeather:MaxCitiesPerCycle", 50), 1, 200);
        var maximumOccurrences = Math.Clamp(configuration.GetValue("NaturalWeather:MaxOccurrencesPerCycle", 100), 1, 500);
        return new NaturalWeatherSettings(enabled, creationTime, bettingCloseBuffer, settlementDelay, settlementRetry,
            settlementMaximumRetries, minimumLead, minimumMembers, ensembleModel, cellSelection,
            maximumCities, maximumOccurrences);
    }

    private static TimeOnly ReadTime(string? raw, TimeOnly fallback)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        if (!TimeOnly.TryParseExact(raw.Trim(), ["HH:mm", "H:mm", "HH:mm:ss"], CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var value))
            throw new InvalidOperationException("NaturalWeather:MarketCreationTimeLocal must be a 24-hour HH:mm value.");
        return value;
    }

    private static string Normalize(string? raw, string fallback, string settingName)
    {
        var value = raw?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(value)) return fallback;
        if (value.Length > 40 || value.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '_'))
            throw new InvalidOperationException($"{settingName} contains unsupported characters.");
        return value;
    }
}
