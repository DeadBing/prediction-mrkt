using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Operations;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api.Tests;

public sealed partial class UserAdministrationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Client_statistics_count_executions_and_use_cost_basis_without_inventing_cash_flow(bool postgres)
    {
        await using var host = await Host.CreateAsync(postgres); if (host is null) return;
        var admin = await host.SeedUserAsync(admin: true); var buyer = await host.SeedUserAsync(); var seller = await host.SeedUserAsync();
        var now = DateTimeOffset.UtcNow; Guid buyerAccount;
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
            var wallets = await db.WalletAccounts.Where(x => x.OwnerUserId == buyer.Id || x.OwnerUserId == seller.Id).ToListAsync();
            buyerAccount = wallets.Single(x => x.OwnerUserId == buyer.Id).Id; var sellerAccount = wallets.Single(x => x.OwnerUserId == seller.Id).Id;
            wallets.Single(x => x.Id == buyerAccount).Credit(100_000, now);
            var category = Category.Create("client-stats", "Client stats"); var occurrence = PredictionEvent.Create(category.Id, "client-stats", "Client stats", "test", now);
            var market = Market.Create(occurrence.Id, "client-stats", "Client stats", "Rules for test", MarketTemplate.ManualBinary, now.AddHours(-1), now.AddHours(1), now.AddHours(-2));
            var yes = market.AddOutcome("yes", "Yes", 5000, 0); market.AddOutcome("no", "No", 5000, 1); market.Open(now);
            var sell = Order.Create(sellerAccount, market.Id, yes.Id, OrderSide.Sell, OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4000, 2, Guid.NewGuid(), 1, now);
            var buy = Order.Create(buyerAccount, market.Id, yes.Id, OrderSide.Buy, OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4500, 2, Guid.NewGuid(), 2, now);
            var fill = Fill.Create(sell, buy, 2, now);
            var feeProfile = TradingFeeProfile.Create(category.Id, 1, 0.04m, 0.01m, admin.Id, now);
            fill.ApplyFees(feeProfile);
            buy.ApplyFill(2, now); sell.ApplyFill(2, now);
            var position = Position.Create(buyerAccount, yes.Id); position.Acquire(2, 6000);
            db.AddRange(category, occurrence, market, sell, buy, feeProfile, fill, position);
            db.PositionMovements.Add(PositionMovement.Create(yes.Id, sellerAccount, buyerAccount, PositionMovementType.Trade, 2, $"fill:{fill.Id}", now, 2000));
            await db.SaveChangesAsync();
        }
        using var client = host.Client(); await LoginAsync(client, admin.Email);
        var stats = await JsonOk(await client.GetAsync($"{Clients}/statistics?from={Uri.EscapeDataString(now.AddMinutes(-1).ToString("O"))}&to={Uri.EscapeDataString(now.AddMinutes(1).ToString("O"))}"));
        var metrics = stats.GetProperty("metrics").EnumerateArray().ToDictionary(x => x.GetProperty("id").GetString()!, x => x.GetProperty("value"));
        Assert.Equal(2, metrics["activeUsers"].GetInt32()); Assert.Equal(1, metrics["numberOfTrades"].GetInt32());
        Assert.Equal(8000, metrics["tradingVolume"].GetInt64()); Assert.Equal(108000, metrics["totalEquity"].GetInt64());
        Assert.Equal(2000, metrics["floatingPnl"].GetInt64()); Assert.Equal(2000, metrics["netPnl"].GetInt64()); Assert.Equal(0, metrics["deposits"].GetInt64());
        Assert.Equal(240, metrics["companyPnl"].GetInt64());
        var filtered = await JsonOk(await client.GetAsync($"{Clients}/statistics?userId={buyer.Id}&from={Uri.EscapeDataString(now.AddMinutes(-1).ToString("O"))}&to={Uri.EscapeDataString(now.AddMinutes(1).ToString("O"))}"));
        Assert.Equal(192, filtered.GetProperty("metrics").EnumerateArray().Single(x => x.GetProperty("id").GetString() == "companyPnl").GetProperty("value").GetInt64());
        var feeRevenue = await JsonOk(await client.GetAsync("/api/admin/trading-fees"));
        Assert.Equal(240, feeRevenue.GetProperty("revenue").GetProperty("totalRevenueAtoms").GetInt64());
        Assert.Equal(0.03m, feeRevenue.GetProperty("revenue").GetProperty("effectiveFeeRate").GetDecimal());
        using var owner = host.Client(); await LoginAsync(owner, buyer.Email);
        var orderRows = await JsonOk(await owner.GetAsync("/api/account/orders"));
        var orderRow = Assert.Single(orderRows.EnumerateArray());
        Assert.Equal(192, orderRow.GetProperty("totalFeeAtoms").GetInt64());
        Assert.Equal(1, orderRow.GetProperty("fillCount").GetInt32());
        var ownFill = Assert.Single(orderRow.GetProperty("fills").EnumerateArray());
        Assert.Equal(192, ownFill.GetProperty("feeAtoms").GetInt64());
        Assert.Equal(0.04m, ownFill.GetProperty("appliedFeeRate").GetDecimal());
        Assert.Equal(1, ownFill.GetProperty("feeProfileRevision").GetInt64());
        var users = await JsonOk(await client.GetAsync($"{Clients}/users?hasTradingActivity=true&hasOpenPositions=true"));
        Assert.Equal(buyer.Id, users.GetProperty("items")[0].GetProperty("id").GetGuid());
        Assert.Equal(buyerAccount, users.GetProperty("items")[0].GetProperty("accountId").GetGuid());
    }

    [Fact]
    public async Task Client_schema_upgrade_preserves_existing_money_and_reports_legacy_pnl_as_unknown()
    {
        await using var host = await Host.CreateAsync(true); if (host is null) return;
        const string previous = "20260911110508_FootballOddsMarkets";
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
            await db.Database.MigrateAsync(previous);
        }
        var user = await SeedLegacyStatisticsUserAsync(host); var admin = await SeedLegacyStatisticsUserAsync(host, admin: true);
        Guid movementId = Guid.NewGuid(); var now = DateTimeOffset.UtcNow;
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
            var wallet = await db.WalletAccounts.SingleAsync(x => x.OwnerUserId == user.Id); wallet.Credit(54321, now);
            var category = Category.Create("legacy", "Legacy"); var occurrence = PredictionEvent.Create(category.Id, "legacy", "Legacy", "Preserved", now);
            var market = Market.Create(occurrence.Id, "legacy", "Legacy", "Legacy test rules", MarketTemplate.ManualBinary, now, now.AddHours(1), now);
            var yes = market.AddOutcome("yes", "Yes", 5000, 0); market.AddOutcome("no", "No", 5000, 1);
            db.AddRange(category, occurrence, market); await db.SaveChangesAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO position_movements (\"Id\", \"OutcomeId\", \"FromAccountId\", \"ToAccountId\", \"Type\", \"Quantity\", \"Reference\", \"CreatedAt\") VALUES ({movementId}, {yes.Id}, {wallet.Id}, NULL, 'Settlement', 1, 'legacy-settlement', {now})");
            await db.Database.MigrateAsync();
            db.ChangeTracker.Clear();
            Assert.Equal(54321, (await db.WalletAccounts.SingleAsync(x => x.Id == wallet.Id)).AvailableAtoms);
            Assert.Null((await db.PositionMovements.SingleAsync(x => x.Id == movementId)).RealizedPnlAtoms);
            Assert.Equal(12, await db.ClientRiskRules.CountAsync()); Assert.Empty(await db.ClientPayments.ToListAsync());
            Assert.False(db.Database.HasPendingModelChanges());
        }
        using var client = host.Client(); await LoginAsync(client, admin.Email);
        var stats = await JsonOk(await client.GetAsync($"{Clients}/statistics")); Assert.False(stats.GetProperty("pnlHistoryComplete").GetBoolean());
        Assert.Equal(JsonValueKind.Null, stats.GetProperty("metrics").EnumerateArray().Single(x => x.GetProperty("id").GetString() == "netPnl").GetProperty("value").ValueKind);
        // The legacy client signs in with its original password after the account split (ADR 0004); that client session is
        // the history the client-operations rollback guard protects. Administrator sign-ins are not client sessions.
        using (var participant = host.Client()) await LoginAsync(participant, user.Email);
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
            var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.MigrateAsync(previous));
            Assert.Contains("history exists", error.MessageText);
            Assert.Equal(54321, (await db.WalletAccounts.SingleAsync(x => x.OwnerUserId == user.Id)).AvailableAtoms);
        }
    }

    [Fact]
    public async Task Postgres_profile_rank_and_history_preserve_totals_when_only_ten_recent_markets_are_returned()
    {
        await using var host = await Host.CreateAsync(postgres: true);
        if (host is null) return;
        var owner = await host.SeedUserAsync();
        await host.WithDbAsync(async db =>
        {
            var now = DateTimeOffset.UtcNow;
            var profile = await db.UserProfiles.SingleAsync(p => p.UserId == owner.Id);
            profile.Update(null, null, true, now);
            var wallet = await db.WalletAccounts.SingleAsync(w => w.OwnerUserId == owner.Id);
            var category = Category.Create("standings", "Standings");
            var occurrence = PredictionEvent.Create(category.Id, "audit-results", "Tournament", null, now.AddDays(-30));
            db.AddRange(category, occurrence);
            for (var i = 0; i < 11; i++)
            {
                var market = ProfileEquityContractTests.CreateBinary(occurrence.Id, $"result-{i}", now.AddDays(-30));
                ProfileEquityContractTests.Settle(market, now.AddDays(-i));
                db.AddRange(market, ProfileEquityContractTests.Realize(wallet.Id, market.Outcomes.First().Id, 900, 1000));
            }
        });
        using var client = host.Client();
        var profileResult = await JsonOk(await client.GetAsync($"/api/profiles/{owner.Profile.Handle}"));
        var stats = profileResult.GetProperty("stats");
        Assert.Equal(1, stats.GetProperty("rank").GetInt32());
        Assert.Equal(1100, stats.GetProperty("realizedPnlAtoms").GetInt64());
        Assert.Equal(11, stats.GetProperty("settledMarkets").GetInt32());
        Assert.Equal(10, profileResult.GetProperty("recentMarkets").GetArrayLength());
        var standings = await JsonOk(await client.GetAsync("/api/leaderboard?period=all"));
        var leader = Assert.Single(standings.GetProperty("entries").EnumerateArray());
        Assert.Equal(11, leader.GetProperty("streak").GetInt32());
        Assert.Equal(10000, leader.GetProperty("accuracyBps").GetInt32());
    }

    [Fact]
    public async Task Tenancy_upgrade_preserves_both_taken_slugs_and_accepts_platform_registrations_from_the_previous_binary()
    {
        await using var host = await Host.CreateAsync(postgres: true);
        if (host is null) return;
        var original = Guid.NewGuid();
        var alternate = Guid.NewGuid();
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        await db.Database.MigrateAsync("20261017121002_WhiteLabelVisibility");
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO whitelabels ("Id","Slug","Name","Status","IsDefault","CreatedAt","UpdatedAt")
            VALUES ({original},'premarex','Existing brand','Draft',false,now(),now()),
                   ({alternate},'premarex-platform','Second existing brand','Draft',false,now(),now())
            """);
        var before = await SeedLegacyStatisticsUserAsync(host);
        var wallet = await db.WalletAccounts.SingleAsync(w => w.OwnerUserId == before.Id);
        wallet.Credit(12_345, DateTimeOffset.UtcNow);
        await db.SaveChangesAsync();
        await TenancyUpgrade.MigrateAsync(db);
        var platform = PredictionMarket.Domain.Branding.WhiteLabel.PlatformId;
        Assert.Equal("premarex", (await db.WhiteLabels.FindAsync(original))!.Slug);
        Assert.Equal("premarex-platform", (await db.WhiteLabels.FindAsync(alternate))!.Slug);
        Assert.Equal("premarex-platform-2", (await db.WhiteLabels.FindAsync(platform))!.Slug);
        Assert.Equal(12_345, (await db.WalletAccounts.AsNoTracking().SingleAsync(w => w.OwnerUserId == before.Id)).AvailableAtoms);
        var after = await SeedLegacyStatisticsUserAsync(host);
        foreach (var id in new[] { before.Id, after.Id })
        {
            var user = await db.Users.AsNoTracking().Include(u => u.Profile).Include(u => u.Account).SingleAsync(u => u.Id == id);
            Assert.Equal(platform, user.WhiteLabelId);
            Assert.Equal(platform, user.Profile.WhiteLabelId);
            Assert.False(string.IsNullOrEmpty(user.Account!.PasswordHash));
        }
        var safety = await db.PlatformSafetyStates.SingleAsync();
        safety.StopForReconciliationDrift(Guid.NewGuid(), ["Test reconciliation drift"], DateTimeOffset.UtcNow);
        await db.SaveChangesAsync();
        var rejected = await Assert.ThrowsAsync<PostgresException>(() => SeedLegacyStatisticsUserAsync(host));
        Assert.Equal(PostgresErrorCodes.CheckViolation, rejected.SqlState);
        Assert.Equal(2, await db.Users.CountAsync());
    }

    private static async Task<User> SeedLegacyStatisticsUserAsync(Host host, bool admin = false)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PredictionMarketDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var now = DateTimeOffset.UtcNow;
        var user = User.Register($"legacy-statistics-{Guid.NewGuid():N}@example.test", "Legacy statistics user", now);
        user.SetPasswordHash(scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>().HashPassword(user, Password), now);
        // The previous schema deliberately lacks IsSuperAdmin; write only its original identity columns.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO users ("Id", "Email", "NormalizedEmail", "PasswordLoginEnabled", "PasswordHash", "Role", "IsBlocked", "CreatedAt", "UpdatedAt")
            VALUES ({user.Id}, {user.Email}, {user.NormalizedEmail}, {user.PasswordLoginEnabled}, {user.Account!.PasswordHash}, {(admin ? "Admin" : user.Role.ToString())}, {user.IsBlocked}, {user.CreatedAt}, {user.UpdatedAt})
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO user_profiles ("UserId", "Handle", "DisplayName", "IsPublic", "CreatedAt", "UpdatedAt")
            VALUES ({user.Id}, {user.Profile.Handle}, {user.Profile.DisplayName}, {user.Profile.IsPublic}, {user.Profile.CreatedAt}, {user.Profile.UpdatedAt})
            """);
        db.WalletAccounts.Add(WalletAccount.CreateUser(user.Id, now));
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        // The tenancy upgrade moves a legacy administrator to admin_accounts with the same ID and credentials, and it
        // then signs in through the administrator endpoint (ADR 0004).
        if (admin) AdminEmails[user.Email] = true;
        return user;
    }
}
