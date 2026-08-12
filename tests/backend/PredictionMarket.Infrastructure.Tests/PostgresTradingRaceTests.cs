using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Safety;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class PostgresTradingRaceTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 12, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Previous_schema_upgrades_to_resolution_safety_workflow_with_operational_gate_seed()
    {
        await using var database = await RaceDatabase.TryCreateAsync(applyMigrations: false);
        if (database is null) return;
        await using var db = database.CreateDbContext();

        await db.Database.MigrateAsync("20260811172706_GoogleExternalLogin");
        await db.Database.MigrateAsync();

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        var safety = await db.Set<PlatformSafetyState>().SingleAsync();
        Assert.Equal(PlatformSafetyState.SingletonId, safety.Id);
        Assert.False(safety.IsStopped);
    }

    [Fact]
    public async Task Concurrent_complementary_places_mint_one_fully_backed_set_batch()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return; // Local runs without CI PostgreSQL remain available; CI always supplies it.
        var seeded = await database.SeedMarketAsync();
        var start = NewStartSignal();

        var yesTask = PlaceAfterStartAsync(database, start.Task, new PlaceOrderCommand(
            seeded.FirstWalletId, seeded.MarketId, seeded.YesOutcomeId, OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 6_000, 5, Guid.NewGuid()));
        var noTask = PlaceAfterStartAsync(database, start.Task, new PlaceOrderCommand(
            seeded.SecondWalletId, seeded.MarketId, seeded.NoOutcomeId, OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 5_000, 5, Guid.NewGuid()));

        start.SetResult();
        var results = await Task.WhenAll(yesTask, noTask);

        Assert.Equal(
            [OrderStatus.Open, OrderStatus.Filled],
            results.Select(x => x.Status).OrderBy(x => x).ToArray());
        await using var verify = database.CreateDbContext();
        Assert.Equal(2, await verify.Orders.CountAsync(x => x.MarketId == seeded.MarketId && x.Status == OrderStatus.Filled));
        Assert.Equal(2, await verify.Fills.CountAsync(x => x.MarketId == seeded.MarketId));
        var collateral = await verify.MarketCollaterals.SingleAsync(x => x.MarketId == seeded.MarketId);
        Assert.Equal(5, collateral.OutstandingSets);
        Assert.Equal(50_000, collateral.LockedAtoms);
        var collateralWallet = await verify.WalletAccounts.SingleAsync(x => x.Id == collateral.AccountId);
        Assert.Equal(collateral.LockedAtoms, collateralWallet.AvailableAtoms);
        Assert.Equal(0, collateralWallet.ReservedAtoms);
        var positions = await verify.Positions
            .Where(x => x.AccountId == seeded.FirstWalletId || x.AccountId == seeded.SecondWalletId)
            .ToListAsync();
        Assert.Equal(2, positions.Count);
        Assert.All(positions, position => Assert.Equal(5, position.Quantity));
        await AssertBalancedJournalsAsync(verify);
    }

    [Fact]
    public async Task Persisted_platform_stop_blocks_a_real_postgres_place_without_partial_reservation()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var seeded = await database.SeedMarketAsync();
        await using (var stopDb = database.CreateDbContext())
        {
            var state = await stopDb.Set<PlatformSafetyState>().SingleAsync();
            state.StopForReconciliationDrift(seeded.MarketId, ["collateral mismatch"], Now.AddMinutes(1));
            await stopDb.SaveChangesAsync();
        }

        await using (var commandDb = database.CreateDbContext())
        {
            var error = await Assert.ThrowsAsync<DomainException>(() => Service(commandDb).PlaceAsync(
                new PlaceOrderCommand(
                    seeded.FirstWalletId, seeded.MarketId, seeded.YesOutcomeId, OrderSide.Buy,
                    OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 6_000, 5, Guid.NewGuid())));
            Assert.Contains("safe-stop", error.Message, StringComparison.OrdinalIgnoreCase);
        }

        await using var verify = database.CreateDbContext();
        Assert.Empty(await verify.Orders.Where(x => x.MarketId == seeded.MarketId).ToListAsync());
        var wallet = await verify.WalletAccounts.SingleAsync(x => x.Id == seeded.FirstWalletId);
        Assert.Equal(100_000, wallet.AvailableAtoms);
        Assert.Equal(0, wallet.ReservedAtoms);
    }

    [Fact]
    public async Task Concurrent_cancel_and_fill_has_one_legal_outcome_without_double_release()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var seeded = await database.SeedMarketAsync();
        Guid restingOrderId;
        await using (var setup = database.CreateDbContext())
        {
            var result = await Service(setup).PlaceAsync(new PlaceOrderCommand(
                seeded.FirstWalletId, seeded.MarketId, seeded.YesOutcomeId, OrderSide.Buy,
                OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 6_000, 5, Guid.NewGuid()));
            restingOrderId = result.OrderId;
        }

        var start = NewStartSignal();
        var cancelTask = CancelAfterStartAsync(database, start.Task, seeded.FirstWalletId, restingOrderId);
        var fillTask = PlaceAfterStartAsync(database, start.Task, new PlaceOrderCommand(
            seeded.SecondWalletId, seeded.MarketId, seeded.NoOutcomeId, OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 5_000, 5, Guid.NewGuid()));

        start.SetResult();
        await Task.WhenAll(cancelTask, fillTask);

        await using var verify = database.CreateDbContext();
        var orders = await verify.Orders.Where(x => x.MarketId == seeded.MarketId).OrderBy(x => x.BookSequence).ToListAsync();
        var wallets = await verify.WalletAccounts
            .Where(x => x.Id == seeded.FirstWalletId || x.Id == seeded.SecondWalletId)
            .ToDictionaryAsync(x => x.Id);
        var collateral = await verify.MarketCollaterals.SingleAsync(x => x.MarketId == seeded.MarketId);
        var fillCount = await verify.Fills.CountAsync(x => x.MarketId == seeded.MarketId);

        if (fillCount == 0)
        {
            Assert.Equal([OrderStatus.Cancelled, OrderStatus.Open], orders.Select(x => x.Status));
            Assert.Equal(0, collateral.OutstandingSets);
            Assert.Equal(100_000, wallets[seeded.FirstWalletId].AvailableAtoms);
            Assert.Equal(0, wallets[seeded.FirstWalletId].ReservedAtoms);
            Assert.Equal(75_000, wallets[seeded.SecondWalletId].AvailableAtoms);
            Assert.Equal(25_000, wallets[seeded.SecondWalletId].ReservedAtoms);
        }
        else
        {
            Assert.Equal(2, fillCount);
            Assert.All(orders, order => Assert.Equal(OrderStatus.Filled, order.Status));
            Assert.Equal(5, collateral.OutstandingSets);
            Assert.All(wallets.Values, wallet => Assert.Equal(0, wallet.ReservedAtoms));
            Assert.Equal(150_000, wallets.Values.Sum(wallet => wallet.AvailableAtoms));
        }

        Assert.All(wallets.Values, wallet =>
        {
            Assert.True(wallet.AvailableAtoms >= 0);
            Assert.True(wallet.ReservedAtoms >= 0);
        });
        await AssertBalancedJournalsAsync(verify);
    }

    [Fact]
    public async Task Reused_expire_service_does_not_overwrite_an_intervening_cancel_release()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var seeded = await database.SeedMarketAsync();
        var orderIds = new List<Guid>();
        for (var index = 0; index < 3; index++)
        {
            await using var placeDb = database.CreateDbContext();
            var placed = await Service(placeDb).PlaceAsync(new PlaceOrderCommand(
                seeded.FirstWalletId, seeded.MarketId, seeded.YesOutcomeId, OrderSide.Buy,
                OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 1_000, 5, Guid.NewGuid()));
            orderIds.Add(placed.OrderId);
        }

        await using var reusedDb = database.CreateDbContext();
        var reusedService = Service(reusedDb);
        await reusedService.ExpireAsync(seeded.FirstWalletId, orderIds[0]);
        await using (var cancelDb = database.CreateDbContext())
            await Service(cancelDb).CancelAsync(seeded.FirstWalletId, orderIds[1]);
        await reusedService.ExpireAsync(seeded.FirstWalletId, orderIds[2]);

        await using var verify = database.CreateDbContext();
        var wallet = await verify.WalletAccounts.SingleAsync(x => x.Id == seeded.FirstWalletId);
        Assert.Equal(100_000, wallet.AvailableAtoms);
        Assert.Equal(0, wallet.ReservedAtoms);
        var statuses = await verify.Orders.Where(x => orderIds.Contains(x.Id))
            .OrderBy(x => x.BookSequence).Select(x => x.Status).ToArrayAsync();
        Assert.Equal([OrderStatus.Expired, OrderStatus.Cancelled, OrderStatus.Expired], statuses);
        var market = await verify.Markets.SingleAsync(x => x.Id == seeded.MarketId);
        Assert.Equal(6, market.BookVersion);
        await AssertBalancedJournalsAsync(verify);
    }

    private static TaskCompletionSource NewStartSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async Task<PlaceOrderResult> PlaceAfterStartAsync(
        RaceDatabase database,
        Task start,
        PlaceOrderCommand command)
    {
        await start;
        await using var db = database.CreateDbContext();
        return await Service(db).PlaceAsync(command);
    }

    private static async Task<CancelOrderResult?> CancelAfterStartAsync(
        RaceDatabase database,
        Task start,
        Guid accountId,
        Guid orderId)
    {
        await start;
        await using var db = database.CreateDbContext();
        return await Service(db).CancelAsync(accountId, orderId);
    }

    private static EfOrderCommandService Service(PredictionMarketDbContext db) =>
        new(db, new OrderMatchingEngine(), new FixedTimeProvider(Now), new ConfigurationBuilder().Build());

    private static async Task AssertBalancedJournalsAsync(PredictionMarketDbContext db)
    {
        var journals = await db.LedgerJournals.Include(x => x.Entries).ToListAsync();
        Assert.NotEmpty(journals);
        Assert.All(journals, journal => Assert.Equal(0, journal.Entries.Sum(entry => entry.AmountAtoms)));
    }

    private sealed class RaceDatabase : IAsyncDisposable
    {
        private readonly string _adminConnectionString;
        private readonly string _databaseName;

        private RaceDatabase(string adminConnectionString, string connectionString, string databaseName)
        {
            _adminConnectionString = adminConnectionString;
            ConnectionString = connectionString;
            _databaseName = databaseName;
        }

        public string ConnectionString { get; }

        public static async Task<RaceDatabase?> TryCreateAsync(bool applyMigrations = true)
        {
            var configured = Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
                ?? Environment.GetEnvironmentVariable("ConnectionStrings:Postgres");
            if (string.IsNullOrWhiteSpace(configured)) return null;

            var databaseName = $"prediction_market_race_{Guid.NewGuid():N}";
            var adminBuilder = new NpgsqlConnectionStringBuilder(configured) { Database = "postgres", Pooling = false };
            var testBuilder = new NpgsqlConnectionStringBuilder(configured) { Database = databaseName };
            await using (var admin = new NpgsqlConnection(adminBuilder.ConnectionString))
            {
                await admin.OpenAsync();
                await using var create = new NpgsqlCommand($"CREATE DATABASE \"{databaseName}\"", admin);
                await create.ExecuteNonQueryAsync();
            }

            var result = new RaceDatabase(adminBuilder.ConnectionString, testBuilder.ConnectionString, databaseName);
            if (applyMigrations)
            {
                await using var db = result.CreateDbContext();
                await db.Database.MigrateAsync();
            }
            return result;
        }

        public PredictionMarketDbContext CreateDbContext() => new(
            new DbContextOptionsBuilder<PredictionMarketDbContext>().UseNpgsql(ConnectionString).Options);

        public async Task<SeededMarket> SeedMarketAsync()
        {
            await using var db = CreateDbContext();
            var category = Category.Create($"race-{Guid.NewGuid():N}", "Race tests");
            var predictionEvent = PredictionEvent.Create(category.Id, $"race-{Guid.NewGuid():N}", "Race event", null, Now);
            var market = Market.Create(predictionEvent.Id, $"race-{Guid.NewGuid():N}", "Concurrent market",
                "Two-outcome market for real PostgreSQL concurrency verification.", MarketTemplate.ManualBinary,
                Now.AddHours(-1), Now.AddHours(1), Now.AddHours(-2));
            var yes = market.AddOutcome("yes", "Yes", 5_000, 0);
            var no = market.AddOutcome("no", "No", 5_000, 1);
            market.Open(Now);
            var (firstUser, firstWallet) = UserWallet("first");
            var (secondUser, secondWallet) = UserWallet("second");
            var collateralWallet = WalletAccount.CreateSystem(WalletAccountKind.MarketCollateral, "Race collateral", Now);
            db.AddRange(category, predictionEvent, market, firstUser, secondUser, firstWallet, secondWallet, collateralWallet,
                MarketCollateral.Create(market.Id, collateralWallet.Id));
            await db.SaveChangesAsync();
            return new SeededMarket(market.Id, yes.Id, no.Id, firstWallet.Id, secondWallet.Id);
        }

        public async ValueTask DisposeAsync()
        {
            if (!_databaseName.StartsWith("prediction_market_race_", StringComparison.Ordinal)) return;
            NpgsqlConnection.ClearAllPools();
            await using var admin = new NpgsqlConnection(_adminConnectionString);
            await admin.OpenAsync();
            await using (var terminate = new NpgsqlCommand(
                "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = @database AND pid <> pg_backend_pid()", admin))
            {
                terminate.Parameters.AddWithValue("database", _databaseName);
                await terminate.ExecuteNonQueryAsync();
            }
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{_databaseName}\"", admin);
            await drop.ExecuteNonQueryAsync();
        }

        private static (User User, WalletAccount Wallet) UserWallet(string prefix)
        {
            var user = User.RegisterExternal($"{prefix}-{Guid.NewGuid():N}@example.com", prefix, Now);
            var wallet = WalletAccount.CreateUser(user.Id, Now);
            wallet.Credit(100_000, Now);
            return (user, wallet);
        }
    }

    private sealed record SeededMarket(
        Guid MarketId,
        Guid YesOutcomeId,
        Guid NoOutcomeId,
        Guid FirstWalletId,
        Guid SecondWalletId);

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
