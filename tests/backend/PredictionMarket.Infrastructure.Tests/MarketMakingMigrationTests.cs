using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class MarketMakingMigrationTests
{
    private const string Previous = "20260923073808_ClientOperations";
    private const string Current = "20261009095628_MarketMakingControl";

    [Fact]
    public void Upgrade_defaults_off_and_rollback_preserves_financial_authority_and_configuration_history()
    {
        using var db = new PredictionMarketDbContext(new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseNpgsql("Host=localhost;Database=model_only;Username=model_only;Password=model_only").Options);
        var up = db.GetService<IMigrator>().GenerateScript(Previous, Current);
        var down = db.GetService<IMigrator>().GenerateScript(Current, Previous);
        Assert.Contains("EXCHANGE_ONLY", up, StringComparison.Ordinal);
        Assert.Contains("\"IsSuperAdmin\" boolean NOT NULL DEFAULT FALSE", up, StringComparison.Ordinal);
        Assert.Contains("\"PnlBasisVersion\" integer NOT NULL DEFAULT 0", up, StringComparison.Ordinal);
        Assert.Contains("UPDATE market_maker_configs SET \"Enabled\" = FALSE", up, StringComparison.Ordinal);
        Assert.Contains("9000000000000000", up, StringComparison.Ordinal);
        Assert.Contains("LOCK TABLE system_trading_settings", down, StringComparison.Ordinal);
        Assert.Contains("Cannot roll back MarketMakingControl", down, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Fresh_and_realistic_old_schema_upgrade_keep_legacy_capital_orders_and_balanced_journal(bool upgrade)
    {
        var configured = Environment.GetEnvironmentVariable("ConnectionStrings__Postgres");
        if (string.IsNullOrWhiteSpace(configured)) return;
        await using var database = await Database.CreateAsync(configured);
        Guid? orderId = null; Guid? capitalMarketId = null; Guid? adminId = null;
        await using (var db = database.Context())
        {
            if (upgrade) await db.GetService<IMigrator>().MigrateAsync(Previous);
            else await db.Database.MigrateAsync();
        }
        if (upgrade)
        {
            await using var old = new OldSchemaContext(new DbContextOptionsBuilder<OldSchemaContext>().UseNpgsql(database.ConnectionString).Options);
            var now = new DateTimeOffset(2026, 10, 9, 10, 0, 0, TimeSpan.Zero);
            // The previous release stored administrators as client rows with the Admin role.
            var admin = User.RegisterExternal("legacy-admin@example.test", "Legacy administrator", now);
            var checker = User.RegisterExternal("legacy-checker@example.test", "Legacy checker", now);
            var category = Category.Create("legacy-mm", "Legacy MM");
            var occurrence = PredictionEvent.Create(category.Id, "legacy-mm", "Legacy MM", null, now);
            var market = Market.Create(occurrence.Id, "legacy-mm", "Legacy MM", "Immutable legacy rules", MarketTemplate.ManualBinary,
                now.AddHours(-1), now.AddHours(1), now.AddHours(-2));
            var yes = market.AddOutcome("yes", "Yes", 5000, 0); market.AddOutcome("no", "No", 5000, 1); market.Open(now);
            var treasury = WalletAccount.CreateSystem(WalletAccountKind.Treasury, "Treasury", now); treasury.Credit(1_000_000, now); treasury.Debit(100_000, now);
            var risk = WalletAccount.CreateSystem(WalletAccountKind.MarketMakerRisk, "Existing risk wallet", now); risk.Credit(100_000, now); risk.Reserve(50_000, now);
            var proposal = MarketMakerCapitalProposal.Create(Guid.NewGuid(), market.Id, admin.Id, 0, "{}", now); proposal.Confirm(checker.Id, now);
            var capital = MarketMakerCapital.Create(market.Id, risk.Id); capital.Approve(proposal.Id, 100_000, 20_000, 0);
            var config = MarketMakerConfig.Create(market.Id, risk.Id, now); config.Update(true, 200, 3, 100, 4, 100_000, 100, now);
            var order = Order.Create(risk.Id, market.Id, yes.Id, OrderSide.Buy, OrderTimeInForce.GoodTillCancelled,
                OrderSource.MarketMaker, 5000, 10, Guid.NewGuid(), 1, now);
            var journal = LedgerJournal.Create(LedgerJournalType.Adjustment, "legacy-preserved", "legacy-preserved", now)
                .Add(treasury.Id, LedgerBucket.Available, -100_000).Add(risk.Id, LedgerBucket.Available, 50_000).Add(risk.Id, LedgerBucket.Reserved, 50_000);
            journal.EnsureBalanced();
            old.AddRange(admin, checker, category, occurrence, market, treasury, risk, proposal, capital, config, order, journal);
            await old.SaveChangesAsync(); orderId = order.Id; capitalMarketId = market.Id; adminId = admin.Id;
            await TenancyTestModel.PromoteLegacyAdminsAsync(old, admin.Id, checker.Id);
        }
        await using (var db = database.Context())
        {
            await db.Database.MigrateAsync();
            var settings = await db.SystemTradingSettings.SingleAsync();
            Assert.Equal(SystemTradingSettings.ExchangeOnly, settings.Mode); Assert.Equal(0, settings.Revision);
            Assert.Empty(await db.RiskProfiles.ToListAsync());
            if (upgrade)
            {
                Assert.False((await db.Users.SingleAsync(x => x.Id == adminId)).IsSuperAdmin);
                // The tenancy upgrade keeps the legacy administrator, with its ID, as a platform administrator.
                Assert.False((await db.AdminAccounts.SingleAsync(x => x.Id == adminId)).IsSuperAdmin);
                var capital = await db.MarketMakerCapitals.SingleAsync(x => x.MarketId == capitalMarketId);
                Assert.Equal(0, capital.PnlBasisVersion); Assert.Equal(100_000, capital.FundedAtoms);
                Assert.False((await db.MarketMakerConfigs.SingleAsync()).Enabled);
                var order = await db.Orders.SingleAsync(x => x.Id == orderId);
                Assert.Equal(OrderStatus.Open, order.Status); Assert.Equal(10, order.RemainingQuantity);
                var wallet = await db.WalletAccounts.SingleAsync(x => x.Id == capital.AccountId);
                Assert.Equal(50_000, wallet.AvailableAtoms); Assert.Equal(50_000, wallet.ReservedAtoms);
                var journal = await db.LedgerJournals.Include(x => x.Entries).SingleAsync(x => x.Reference == "legacy-preserved");
                Assert.Equal(0, journal.Entries.Sum(x => x.AmountAtoms)); Assert.Equal(3, journal.Entries.Count);
            }
        }
    }

    private sealed class OldSchemaContext(DbContextOptions<OldSchemaContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.ApplyConfigurationsFromAssembly(typeof(PredictionMarketDbContext).Assembly);
            TradingFeeTestModel.IgnoreFees(modelBuilder);
            modelBuilder.Ignore<SystemTradingSettings>(); modelBuilder.Ignore<RiskProfile>();
            modelBuilder.Ignore<MarketMakingCategorySettings>(); modelBuilder.Ignore<MarketMakingSettingsHistory>();
            modelBuilder.Entity<User>().Ignore(x => x.IsSuperAdmin);
            modelBuilder.Entity<MarketMakerCapital>().Ignore(x => x.PnlBasisVersion);
            TenancyTestModel.IgnoreTenancy(modelBuilder);
        }
    }

    private sealed class Database(string adminConnection, string name, string connectionString) : IAsyncDisposable
    {
        public string ConnectionString => connectionString;
        public PredictionMarketDbContext Context() => new(new DbContextOptionsBuilder<PredictionMarketDbContext>().UseNpgsql(connectionString).Options);
        public static async Task<Database> CreateAsync(string configured)
        {
            var name = $"prediction_mm_migration_{Guid.NewGuid():N}";
            var admin = new NpgsqlConnectionStringBuilder(configured) { Database = "postgres", Pooling = false }.ConnectionString;
            var test = new NpgsqlConnectionStringBuilder(configured) { Database = name, Pooling = false }.ConnectionString;
            await using var connection = new NpgsqlConnection(admin); await connection.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", connection); await create.ExecuteNonQueryAsync();
            return new(admin, name, test);
        }
        public async ValueTask DisposeAsync()
        {
            await using var connection = new NpgsqlConnection(adminConnection); await connection.OpenAsync();
            await using var drop = new NpgsqlCommand($"DROP DATABASE \"{name}\" WITH (FORCE)", connection); await drop.ExecuteNonQueryAsync();
        }
    }
}
