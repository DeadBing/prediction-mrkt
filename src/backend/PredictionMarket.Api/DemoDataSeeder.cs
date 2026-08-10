using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api;

public sealed class DemoDataSeeder(
    PredictionMarketDbContext db,
    IConfiguration configuration,
    IPasswordHasher<User> passwordHasher,
    IMarketMakerService marketMakerService,
    TimeProvider clock,
    ILogger<DemoDataSeeder> logger)
{
    public const long DefaultWelcomeGrantCredits = 100_000;
    private const long TreasuryStartingAtoms = 1_000_000_000;
    private const long MarketMakerGrantAtoms = 100_000_000;
    private const long SeedSets = 100;

    public static long GetWelcomeGrantAtoms(IConfiguration configuration) =>
        MarketConstants.CreditsToAtoms(configuration.GetValue<long?>("Seed:WelcomeGrantCredits") ?? DefaultWelcomeGrantCredits);

    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        var welcomeGrantAtoms = GetWelcomeGrantAtoms(configuration);
        var treasury = await db.WalletAccounts.SingleOrDefaultAsync(x => x.Kind == WalletAccountKind.Treasury, cancellationToken);
        if (treasury is null)
        {
            treasury = WalletAccount.CreateSystem(WalletAccountKind.Treasury, "Demo treasury", now);
            treasury.Credit(TreasuryStartingAtoms, now); db.WalletAccounts.Add(treasury);
        }
        var marketMaker = await db.WalletAccounts.SingleOrDefaultAsync(x => x.Kind == WalletAccountKind.SystemMarketMaker, cancellationToken);
        if (marketMaker is null)
        {
            marketMaker = WalletAccount.CreateSystem(WalletAccountKind.SystemMarketMaker, "System market maker", now);
            db.WalletAccounts.Add(marketMaker); Grant(treasury, marketMaker, MarketMakerGrantAtoms, "seed:mm", now);
        }

        await EnsureUserAsync(configuration["Seed:AdminEmail"] ?? "admin@prediction.local", configuration["Seed:AdminPassword"] ?? "Admin123!ChangeMe", "admin", "Администратор", true, treasury, welcomeGrantAtoms, now, cancellationToken);
        await EnsureUserAsync(configuration["Seed:DemoEmail"] ?? "demo@prediction.local", configuration["Seed:DemoPassword"] ?? "Demo123!ChangeMe", "demo_trader", "Демо-трейдер", false, treasury, welcomeGrantAtoms, now, cancellationToken);

        var crypto = await EnsureCategoryAsync("crypto", "Криптовалюты", 0, cancellationToken);
        var society = await EnsureCategoryAsync("society", "Общество", 1, cancellationToken);
        var sports = await EnsureCategoryAsync("sports", "Спорт", 2, cancellationToken);

        var cryptoEvent = await EnsureEventAsync(crypto.Id, "crypto-hourly", "Часовое движение криптовалют", "Рынки направления цены по часовым свечам Coinbase.", now, cancellationToken);
        var launchEvent = await EnsureEventAsync(society.Id, "mars-launch", "Следующая миссия на Марс", "Демонстрационное событие с ручным разрешением.", now, cancellationToken);
        var championEvent = await EnsureEventAsync(sports.Id, "demo-champion", "Победитель демо-турнира", "Демонстрационный рынок с взаимоисключающими исходами.", now, cancellationToken);

        var seededMarkets = new List<Market>
        {
            await EnsureBinaryMarketAsync(cryptoEvent.Id, "btc-next-hour", "Будет ли BTC выше через час?", MarketTemplate.PriceDirection, now, "BTC-USD", cancellationToken),
            await EnsureBinaryMarketAsync(launchEvent.Id, "launch-on-time", "Состоится ли запуск миссии вовремя?", MarketTemplate.ManualBinary, now, null, cancellationToken),
            await EnsureMultiMarketAsync(championEvent.Id, now, cancellationToken)
        };

        await db.SaveChangesAsync(cancellationToken);
        foreach (var market in seededMarkets)
        {
            await EnsureCollateralAsync(market.Id, marketMaker, now, cancellationToken);
            await EnsureMarketMakerConfigAsync(market.Id, marketMaker.Id, now, cancellationToken);
        }
        await db.SaveChangesAsync(cancellationToken);
        db.ChangeTracker.Clear();

        var seededMarketIds = seededMarkets.Select(x => x.Id).ToArray();
        foreach (var market in await db.Markets.AsNoTracking().Where(x => seededMarketIds.Contains(x.Id) && x.Status == MarketStatus.Open).ToListAsync(cancellationToken))
            await marketMakerService.RefreshMarketAsync(market.Id, cancellationToken);
        logger.LogInformation("Demo data is ready. Admin: {AdminEmail}; demo user: {DemoEmail}", configuration["Seed:AdminEmail"], configuration["Seed:DemoEmail"]);
    }

    private async Task EnsureUserAsync(string email, string password, string handle, string displayName, bool admin, WalletAccount treasury, long welcomeGrantAtoms, DateTimeOffset now, CancellationToken ct)
    {
        var normalized = email.Trim().ToUpperInvariant();
        var user = await db.Users.SingleOrDefaultAsync(x => x.NormalizedEmail == normalized, ct);
        if (user is null)
        {
            user = User.Register(email, handle, displayName, now); user.SetPasswordHash(passwordHasher.HashPassword(user, password), now);
            if (admin) user.PromoteToAdmin(now); db.Users.Add(user);
            var wallet = WalletAccount.CreateUser(user.Id, now); db.WalletAccounts.Add(wallet); Grant(treasury, wallet, welcomeGrantAtoms, $"seed:user:{user.Id}", now);
        }
    }

    private async Task<Category> EnsureCategoryAsync(string slug, string title, int sort, CancellationToken ct)
    {
        var category = await db.Categories.SingleOrDefaultAsync(x => x.Slug == slug, ct);
        if (category is null) { category = Category.Create(slug, title); category.Update(title, sort, true); db.Categories.Add(category); }
        return category;
    }

    private async Task<PredictionEvent> EnsureEventAsync(Guid categoryId, string slug, string title, string description, DateTimeOffset now, CancellationToken ct)
    {
        var predictionEvent = await db.Events.SingleOrDefaultAsync(x => x.CategoryId == categoryId && x.Slug == slug, ct);
        if (predictionEvent is null) { predictionEvent = PredictionEvent.Create(categoryId, slug, title, description, now); db.Events.Add(predictionEvent); }
        return predictionEvent;
    }

    private async Task<Market> EnsureBinaryMarketAsync(Guid eventId, string slug, string title, MarketTemplate template, DateTimeOffset now, string? symbol, CancellationToken ct)
    {
        var market = await db.Markets.Include(x => x.Outcomes).SingleOrDefaultAsync(x => x.EventId == eventId && x.Slug == slug, ct);
        if (market is not null) return market;
        market = Market.Create(eventId, slug, title, "Демонстрационные правила. Администратор подтверждает источник и результат.", template, now.AddDays(-1), now.AddDays(30), now);
        market.AddOutcome("yes", "Да", 5_000, 0); market.AddOutcome("no", "Нет", 5_000, 1);
        if (symbol is not null) market.ConfigureCoinbase(symbol, "ONE_HOUR");
        market.Open(now); db.Markets.Add(market); return market;
    }

    private async Task<Market> EnsureMultiMarketAsync(Guid eventId, DateTimeOffset now, CancellationToken ct)
    {
        var market = await db.Markets.Include(x => x.Outcomes).SingleOrDefaultAsync(x => x.EventId == eventId && x.Slug == "champion", ct);
        if (market is not null) return market;
        market = Market.Create(eventId, "champion", "Кто выиграет демо-турнир?", "Победителем становится ровно одна команда из списка.", MarketTemplate.MutuallyExclusive, now.AddDays(-1), now.AddDays(30), now);
        market.AddOutcome("aurora", "Аврора", 4_000, 0); market.AddOutcome("comets", "Кометы", 3_500, 1); market.AddOutcome("orbit", "Орбита", 2_500, 2);
        market.Open(now); db.Markets.Add(market); return market;
    }

    private async Task EnsureCollateralAsync(Guid marketId, WalletAccount marketMaker, DateTimeOffset now, CancellationToken ct)
    {
        if (await db.MarketCollaterals.AnyAsync(x => x.MarketId == marketId, ct)) return;
        var collateralWallet = WalletAccount.CreateSystem(WalletAccountKind.MarketCollateral, $"Collateral {marketId}", now);
        var collateral = MarketCollateral.Create(marketId, collateralWallet.Id); var amount = checked(SeedSets * MarketConstants.PayoutAtoms);
        marketMaker.Debit(amount, now); collateralWallet.Credit(amount, now); collateral.Split(SeedSets);
        db.WalletAccounts.Add(collateralWallet); db.MarketCollaterals.Add(collateral);
        var journal = LedgerJournal.Create(LedgerJournalType.Split, $"seed:split:{marketId}", $"seed:split:{marketId}", now)
            .Add(marketMaker.Id, LedgerBucket.Available, -amount).Add(collateralWallet.Id, LedgerBucket.Collateral, amount);
        journal.EnsureBalanced(); db.LedgerJournals.Add(journal);
        var outcomes = await db.Outcomes.Where(x => x.MarketId == marketId).ToListAsync(ct);
        foreach (var outcome in outcomes)
        {
            var position = Position.Create(marketMaker.Id, outcome.Id); position.Mint(SeedSets); db.Positions.Add(position);
            db.PositionMovements.Add(PositionMovement.Create(outcome.Id, null, marketMaker.Id, PositionMovementType.Mint, SeedSets, $"seed:split:{marketId}", now));
        }
    }

    private async Task EnsureMarketMakerConfigAsync(Guid marketId, Guid accountId, DateTimeOffset now, CancellationToken ct)
    {
        if (!await db.MarketMakerConfigs.AnyAsync(x => x.MarketId == marketId, ct))
            db.MarketMakerConfigs.Add(MarketMakerConfig.Create(marketId, accountId, now));
        if (!await db.MarketMakerStates.AnyAsync(x => x.MarketId == marketId, ct))
            db.MarketMakerStates.Add(MarketMakerState.Create(marketId, now));
    }

    private void Grant(WalletAccount treasury, WalletAccount recipient, long amount, string key, DateTimeOffset now)
    {
        treasury.Debit(amount, now); recipient.Credit(amount, now);
        var journal = LedgerJournal.Create(LedgerJournalType.Grant, key, key, now)
            .Add(treasury.Id, LedgerBucket.Available, -amount).Add(recipient.Id, LedgerBucket.Available, amount);
        journal.EnsureBalanced(); db.LedgerJournals.Add(journal);
    }

}
