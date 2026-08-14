using Microsoft.EntityFrameworkCore;
using Npgsql;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Tests;

/// <summary>
/// Real PostgreSQL coverage for fill execution uniqueness. EF InMemory cannot validate unique indexes, foreign keys
/// or migration preflight SQL. Without <c>ConnectionStrings__Postgres</c> every test returns without asserting, and
/// the suite must not then be reported as schema coverage.
/// </summary>
public sealed class PostgresFillExecutionSchemaTests
{
    private const string PreviousMigration = "20260814101051_NaturalMarkets";
    private static readonly DateTimeOffset Now = new(2026, 8, 14, 20, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Fresh_schema_rejects_duplicate_execution_legs_and_orphan_taker_references()
    {
        await using var database = await FillDatabase.TryCreateAsync();
        if (database is null) return;
        var seeded = await SeedTradeableMarketAsync(database);

        await using var placeDb = database.CreateDbContext();
        var first = await PlaceAsync(placeDb, seeded, seeded.YesOutcomeId, 5_200, seeded.FirstWalletId,
            OrderTimeInForce.GoodTillCancelled);
        Assert.Equal(OrderStatus.Open, first.Status);
        var second = await PlaceAsync(placeDb, seeded, seeded.NoOutcomeId, 4_800, seeded.SecondWalletId,
            OrderTimeInForce.ImmediateOrCancel);
        Assert.Equal(OrderStatus.Filled, second.Status);

        await using var verify = database.CreateDbContext();
        var orders = await verify.Orders.AsNoTracking().Where(x => x.MarketId == seeded.MarketId).ToListAsync();
        Assert.Equal(2, orders.Count);
        Assert.All(orders, order => Assert.Equal(OrderStatus.Filled, order.Status));
        var fills = await verify.Fills.AsNoTracking().Where(x => x.MarketId == seeded.MarketId).ToListAsync();
        Assert.Equal(2, fills.Count);
        Assert.Single(fills.Select(x => x.ExecutionGroupId).Distinct());
        Assert.Equal([0, 1], fills.Select(x => x.ExecutionIndex).OrderBy(x => x).ToArray());

        await using var connection = database.OpenConnection();
        await connection.OpenAsync();
        var duplicate = await InsertFillRawAsync(connection, fills[0], Guid.NewGuid(), fills[0].ExecutionGroupId,
            fills[0].ExecutionIndex, fills[0].TakerOrderId);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, duplicate);
        var orphanTaker = await InsertFillRawAsync(connection, fills[0], Guid.NewGuid(), Guid.NewGuid(),
            fills.Max(x => x.ExecutionIndex) + 1, Guid.NewGuid());
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, orphanTaker);
    }

    [Fact]
    public async Task Upgrade_from_the_previous_schema_keeps_valid_fills_and_adds_uniqueness()
    {
        await using var database = await FillDatabase.TryCreateAsync(applyMigrations: false);
        if (database is null) return;
        await using var db = database.CreateDbContext();
        await db.Database.MigrateAsync(PreviousMigration);
        var seeded = await SeedLegacyFillAsync(database, duplicateGroup: false, orphanTaker: false);

        await db.Database.MigrateAsync();

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        db.ChangeTracker.Clear();
        Assert.Equal(1, await db.Fills.CountAsync(x => x.Id == seeded.FillId));
        await using var connection = database.OpenConnection();
        await connection.OpenAsync();
        Assert.True(await IndexIsUniqueAsync(connection, "IX_fills_ExecutionGroupId_ExecutionIndex"));
        Assert.True(await IndexIsUniqueAsync(connection, "IX_fills_TakerOrderId_ExecutionIndex"));
    }

    [Fact]
    public async Task Upgrade_fails_closed_when_duplicate_execution_legs_already_exist()
    {
        await using var database = await FillDatabase.TryCreateAsync(applyMigrations: false);
        if (database is null) return;
        await using var db = database.CreateDbContext();
        await db.Database.MigrateAsync(PreviousMigration);
        await SeedLegacyFillAsync(database, duplicateGroup: true, orphanTaker: false);

        var exception = await Assert.ThrowsAsync<PostgresException>(() => db.Database.MigrateAsync());
        Assert.Contains("duplicate fill execution grouping", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Upgrade_fails_closed_when_a_taker_order_reference_is_orphaned()
    {
        await using var database = await FillDatabase.TryCreateAsync(applyMigrations: false);
        if (database is null) return;
        await using var db = database.CreateDbContext();
        await db.Database.MigrateAsync(PreviousMigration);
        await SeedLegacyFillAsync(database, duplicateGroup: false, orphanTaker: true);

        var exception = await Assert.ThrowsAsync<PostgresException>(() => db.Database.MigrateAsync());
        Assert.Contains("orphan TakerOrderId", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Downgrade_fails_closed_once_fill_history_exists()
    {
        await using var database = await FillDatabase.TryCreateAsync();
        if (database is null) return;
        var seeded = await SeedTradeableMarketAsync(database);
        await using (var placeDb = database.CreateDbContext())
        {
            await PlaceAsync(placeDb, seeded, seeded.YesOutcomeId, 5_200, seeded.FirstWalletId,
                OrderTimeInForce.GoodTillCancelled);
            await PlaceAsync(placeDb, seeded, seeded.NoOutcomeId, 4_800, seeded.SecondWalletId,
                OrderTimeInForce.ImmediateOrCancel);
        }

        await using var db = database.CreateDbContext();
        var exception = await Assert.ThrowsAsync<PostgresException>(() => db.Database.MigrateAsync(PreviousMigration));
        Assert.Contains("Cannot roll back FillExecutionUniqueness", exception.Message, StringComparison.Ordinal);
        Assert.Equal(2, await db.Fills.CountAsync(x => x.MarketId == seeded.MarketId));

        await using var connection = database.OpenConnection();
        await connection.OpenAsync();
        Assert.True(await IndexIsUniqueAsync(connection, "IX_fills_ExecutionGroupId_ExecutionIndex"));
        Assert.True(await IndexIsUniqueAsync(connection, "IX_fills_TakerOrderId_ExecutionIndex"));
    }

    private static Task<PlaceOrderResult> PlaceAsync(
        PredictionMarketDbContext db,
        SeededMarket seeded,
        Guid outcomeId,
        int priceAtoms,
        Guid walletId,
        OrderTimeInForce timeInForce) =>
        new EfOrderCommandService(db, new OrderMatchingEngine(), new FixedClock(Now),
            new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build())
            .PlaceAsync(new PlaceOrderCommand(
                walletId, seeded.MarketId, outcomeId, OrderSide.Buy, timeInForce,
                OrderSource.Limit, priceAtoms, 1, Guid.NewGuid()));

    private static async Task<SeededMarket> SeedTradeableMarketAsync(FillDatabase database)
    {
        await using var db = database.CreateDbContext();
        var category = Category.Create($"fill-{Guid.NewGuid():N}", "Fill tests");
        var predictionEvent = PredictionEvent.Create(category.Id, $"fill-{Guid.NewGuid():N}", "Fill event", null, Now);
        var market = Market.Create(predictionEvent.Id, $"fill-{Guid.NewGuid():N}", "Fill market",
            "Two-outcome market for fill uniqueness.", MarketTemplate.ManualBinary,
            Now.AddHours(-1), Now.AddHours(1), Now.AddHours(-2));
        var yes = market.AddOutcome("yes", "Yes", 5_000, 0);
        var no = market.AddOutcome("no", "No", 5_000, 1);
        market.Open(Now);
        var first = UserWallet("first");
        var second = UserWallet("second");
        var collateralWallet = WalletAccount.CreateSystem(WalletAccountKind.MarketCollateral, "Fill collateral", Now);
        db.AddRange(category, predictionEvent, market, first.User, second.User, first.Wallet, second.Wallet,
            collateralWallet, MarketCollateral.Create(market.Id, collateralWallet.Id));
        await db.SaveChangesAsync();
        return new SeededMarket(market.Id, yes.Id, no.Id, first.Wallet.Id, second.Wallet.Id);
    }

    private static async Task<LegacyFill> SeedLegacyFillAsync(FillDatabase database, bool duplicateGroup, bool orphanTaker)
    {
        var categoryId = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        var marketId = Guid.NewGuid();
        var yesId = Guid.NewGuid();
        var noId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var walletId = Guid.NewGuid();
        var buyOrderId = Guid.NewGuid();
        var sellOrderId = Guid.NewGuid();
        var fillId = Guid.NewGuid();
        var duplicateId = Guid.NewGuid();
        var groupId = Guid.NewGuid();
        var takerOrderId = orphanTaker ? Guid.NewGuid() : buyOrderId;
        await using var connection = database.OpenConnection();
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO categories ("Id", "Slug", "Title", "IsActive", "SortOrder")
            VALUES (@categoryId, 'fill-legacy', 'Fill legacy', true, 0);
            INSERT INTO events ("Id", "CategoryId", "Slug", "Title", "CreatedAt", "UpdatedAt", "Grouping")
            VALUES (@eventId, @categoryId, 'fill-legacy-event', 'Fill legacy', @now, @now, 'None');
            INSERT INTO markets ("Id", "EventId", "Slug", "Title", "Rules", "Template", "Status", "PayoutAtoms",
                                 "OpensAt", "ClosesAt", "BookVersion", "CreatedAt", "UpdatedAt")
            VALUES (@marketId, @eventId, 'fill-legacy-market', 'Fill legacy', 'Rules', 'ManualBinary', 'Open', 10000,
                    @now, @closesAt, 0, @now, @now);
            INSERT INTO outcomes ("Id", "MarketId", "Slug", "Title", "InitialProbabilityBps", "SortOrder")
            VALUES (@yesId, @marketId, 'yes', 'Yes', 5000, 0),
                   (@noId, @marketId, 'no', 'No', 5000, 1);
            INSERT INTO users ("Id", "Email", "NormalizedEmail", "PasswordLoginEnabled", "PasswordHash", "Role",
                               "IsBlocked", "CreatedAt", "UpdatedAt")
            VALUES (@userId, 'fill-legacy@example.test', 'FILL-LEGACY@EXAMPLE.TEST', false, NULL, 'User', false, @now, @now);
            INSERT INTO wallet_accounts ("Id", "Kind", "OwnerUserId", "Name", "AvailableAtoms", "ReservedAtoms", "CreatedAt", "UpdatedAt")
            VALUES (@walletId, 'User', @userId, 'Fill wallet', 100000, 0, @now, @now);
            INSERT INTO orders ("Id", "AccountId", "MarketId", "OutcomeId", "Side", "TimeInForce", "Source",
                                "Status", "LimitPriceAtoms", "Quantity", "FilledQuantity", "ClientOrderId",
                                "BookSequence", "SelfTradePrevented", "CreatedAt", "UpdatedAt")
            VALUES (@buyOrderId, @walletId, @marketId, @yesId, 'Buy', 'GoodTillCancelled', 'Limit',
                    'Filled', 5200, 1, 1, @buyClientId, 1, false, @now, @now),
                   (@sellOrderId, @walletId, @marketId, @yesId, 'Sell', 'GoodTillCancelled', 'Limit',
                    'Filled', 5200, 1, 1, @sellClientId, 2, false, @now, @now);
            INSERT INTO fills ("Id", "MarketId", "OutcomeId", "BuyOrderId", "SellOrderId", "MakerOrderId", "TakerOrderId",
                               "BuyerAccountId", "SellerAccountId", "Kind", "ExecutionGroupId", "PriceAtoms", "Quantity",
                               "GrossAtoms", "MatchSequence", "ExecutionIndex", "CreatedAt")
            VALUES (@fillId, @marketId, @yesId, @buyOrderId, @sellOrderId, @sellOrderId, @takerOrderId,
                    @walletId, @walletId, 'Trade', @groupId, 5200, 1, 5200, 1, 0, @now);
            """, connection);
        command.Parameters.AddWithValue("categoryId", categoryId);
        command.Parameters.AddWithValue("eventId", eventId);
        command.Parameters.AddWithValue("marketId", marketId);
        command.Parameters.AddWithValue("yesId", yesId);
        command.Parameters.AddWithValue("noId", noId);
        command.Parameters.AddWithValue("userId", userId);
        command.Parameters.AddWithValue("walletId", walletId);
        command.Parameters.AddWithValue("buyOrderId", buyOrderId);
        command.Parameters.AddWithValue("sellOrderId", sellOrderId);
        command.Parameters.AddWithValue("fillId", fillId);
        command.Parameters.AddWithValue("takerOrderId", takerOrderId);
        command.Parameters.AddWithValue("groupId", groupId);
        command.Parameters.AddWithValue("buyClientId", Guid.NewGuid());
        command.Parameters.AddWithValue("sellClientId", Guid.NewGuid());
        command.Parameters.AddWithValue("now", Now);
        command.Parameters.AddWithValue("closesAt", Now.AddHours(1));
        await command.ExecuteNonQueryAsync();

        if (duplicateGroup)
        {
            await using var duplicate = new NpgsqlCommand(
                """
                INSERT INTO fills ("Id", "MarketId", "OutcomeId", "BuyOrderId", "SellOrderId", "MakerOrderId", "TakerOrderId",
                                   "BuyerAccountId", "SellerAccountId", "Kind", "ExecutionGroupId", "PriceAtoms", "Quantity",
                                   "GrossAtoms", "MatchSequence", "ExecutionIndex", "CreatedAt")
                VALUES (@duplicateId, @marketId, @yesId, @buyOrderId, @sellOrderId, @sellOrderId, @takerOrderId,
                        @walletId, @walletId, 'Trade', @groupId, 5200, 1, 5200, 2, 0, @now);
                """, connection);
            duplicate.Parameters.AddWithValue("duplicateId", duplicateId);
            duplicate.Parameters.AddWithValue("marketId", marketId);
            duplicate.Parameters.AddWithValue("yesId", yesId);
            duplicate.Parameters.AddWithValue("buyOrderId", buyOrderId);
            duplicate.Parameters.AddWithValue("sellOrderId", sellOrderId);
            duplicate.Parameters.AddWithValue("takerOrderId", takerOrderId);
            duplicate.Parameters.AddWithValue("walletId", walletId);
            duplicate.Parameters.AddWithValue("groupId", groupId);
            duplicate.Parameters.AddWithValue("now", Now);
            await duplicate.ExecuteNonQueryAsync();
        }

        return new LegacyFill(fillId);
    }

    private static async Task<string?> InsertFillRawAsync(
        NpgsqlConnection connection,
        Fill template,
        Guid fillId,
        Guid executionGroupId,
        int executionIndex,
        Guid takerOrderId)
    {
        try
        {
            await using var command = new NpgsqlCommand(
                """
                INSERT INTO fills ("Id", "MarketId", "OutcomeId", "BuyOrderId", "SellOrderId", "MakerOrderId", "TakerOrderId",
                                   "BuyerAccountId", "SellerAccountId", "Kind", "ExecutionGroupId", "PriceAtoms", "Quantity",
                                   "GrossAtoms", "MatchSequence", "ExecutionIndex", "CreatedAt")
                VALUES (@id, @marketId, @outcomeId, @buyOrderId, @sellOrderId, @makerOrderId, @takerOrderId,
                        @buyerAccountId, @sellerAccountId, @kind, @groupId, @price, @quantity, @gross, @matchSequence,
                        @executionIndex, @now);
                """, connection);
            command.Parameters.AddWithValue("id", fillId);
            command.Parameters.AddWithValue("marketId", template.MarketId);
            command.Parameters.AddWithValue("outcomeId", template.OutcomeId);
            command.Parameters.AddWithValue("buyOrderId", template.BuyOrderId);
            command.Parameters.AddWithValue("sellOrderId", (object?)template.SellOrderId ?? DBNull.Value);
            command.Parameters.AddWithValue("makerOrderId", template.MakerOrderId);
            command.Parameters.AddWithValue("takerOrderId", takerOrderId);
            command.Parameters.AddWithValue("buyerAccountId", template.BuyerAccountId);
            command.Parameters.AddWithValue("sellerAccountId", (object?)template.SellerAccountId ?? DBNull.Value);
            command.Parameters.AddWithValue("kind", template.Kind.ToString());
            command.Parameters.AddWithValue("groupId", executionGroupId);
            command.Parameters.AddWithValue("price", template.PriceAtoms);
            command.Parameters.AddWithValue("quantity", template.Quantity);
            command.Parameters.AddWithValue("gross", template.GrossAtoms);
            command.Parameters.AddWithValue("matchSequence", template.MatchSequence + 10);
            command.Parameters.AddWithValue("executionIndex", executionIndex);
            command.Parameters.AddWithValue("now", Now);
            await command.ExecuteNonQueryAsync();
            return null;
        }
        catch (PostgresException exception)
        {
            return exception.SqlState;
        }
    }

    private static async Task<bool> IndexIsUniqueAsync(NpgsqlConnection connection, string indexName)
    {
        await using var command = new NpgsqlCommand(
            "SELECT indisunique FROM pg_index WHERE indexrelid = @index::regclass", connection);
        command.Parameters.AddWithValue("index", $"public.\"{indexName}\"");
        return Assert.IsType<bool>(await command.ExecuteScalarAsync());
    }

    private static (User User, WalletAccount Wallet) UserWallet(string prefix)
    {
        var user = User.RegisterExternal($"{prefix}-{Guid.NewGuid():N}@example.test", prefix, Now);
        var wallet = WalletAccount.CreateUser(user.Id, Now);
        wallet.Credit(100_000, Now);
        return (user, wallet);
    }

    private sealed record SeededMarket(
        Guid MarketId,
        Guid YesOutcomeId,
        Guid NoOutcomeId,
        Guid FirstWalletId,
        Guid SecondWalletId);

    private sealed record LegacyFill(Guid FillId);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FillDatabase(string adminConnectionString, string testConnectionString, string databaseName)
        : IAsyncDisposable
    {
        public static async Task<FillDatabase?> TryCreateAsync(bool applyMigrations = true)
        {
            var configured = Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
                ?? Environment.GetEnvironmentVariable("ConnectionStrings:Postgres");
            if (string.IsNullOrWhiteSpace(configured)) return null;

            var databaseName = $"prediction_market_fills_{Guid.NewGuid():N}";
            var adminBuilder = new NpgsqlConnectionStringBuilder(configured) { Database = "postgres", Pooling = false };
            var testBuilder = new NpgsqlConnectionStringBuilder(configured) { Database = databaseName };
            await using (var admin = new NpgsqlConnection(adminBuilder.ConnectionString))
            {
                await admin.OpenAsync();
                await using var create = new NpgsqlCommand($"CREATE DATABASE \"{databaseName}\"", admin);
                await create.ExecuteNonQueryAsync();
            }

            var result = new FillDatabase(adminBuilder.ConnectionString, testBuilder.ConnectionString, databaseName);
            if (applyMigrations)
            {
                await using var db = result.CreateDbContext();
                await db.Database.MigrateAsync();
            }

            return result;
        }

        public PredictionMarketDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<PredictionMarketDbContext>().UseNpgsql(testConnectionString).Options);

        public NpgsqlConnection OpenConnection() => new(testConnectionString);

        public async ValueTask DisposeAsync()
        {
            if (!databaseName.StartsWith("prediction_market_fills_", StringComparison.Ordinal)) return;
            NpgsqlConnection.ClearAllPools();
            await using var admin = new NpgsqlConnection(adminConnectionString);
            await admin.OpenAsync();
            await using (var terminate = new NpgsqlCommand(
                "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = @database AND pid <> pg_backend_pid()", admin))
            {
                terminate.Parameters.AddWithValue("database", databaseName);
                await terminate.ExecuteNonQueryAsync();
            }

            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{databaseName}\"", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
