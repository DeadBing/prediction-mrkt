using Microsoft.EntityFrameworkCore;
using Npgsql;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Domain.Operations;
using PredictionMarket.Domain.Wallet;
using PredictionMarket.Infrastructure.Operations;

namespace PredictionMarket.Infrastructure.Tests;

public sealed partial class PostgresTradingRaceTests
{
    [Fact]
    public async Task Order_accepts_pending_risk_alerts_and_holds_client_eligibility_through_commit()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        var seed = await database.SeedMarketAsync();
        await using var trading = database.CreateDbContext();
        var firstBid = new PlaceOrderCommand(seed.FirstWalletId, seed.MarketId, seed.YesOutcomeId, OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 6_000, 1, Guid.NewGuid());
        Assert.Equal(OrderStatus.Open, (await Service(trading).PlaceAsync(firstBid)).Status);
        trading.ChangeTracker.Clear();

        await using var risk = database.CreateDbContext();
        await using var riskTx = await risk.Database.BeginTransactionAsync();
        var owners = await risk.WalletAccounts.Where(x => x.Id == seed.FirstWalletId || x.Id == seed.SecondWalletId)
            .ToDictionaryAsync(x => x.Id, x => x.OwnerUserId!.Value);
        foreach (var id in owners.Values)
            risk.ClientRiskAlerts.Add(ClientRiskAlert.Create(id, "shared_ip", "shared test network", RiskSeverity.Medium, Now));
        await risk.SaveChangesAsync();

        await using var tradingTx = await trading.Database.BeginTransactionAsync();
        await trading.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '5s'");
        var secondBid = new PlaceOrderCommand(seed.SecondWalletId, seed.MarketId, seed.NoOutcomeId, OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 5_000, 1, Guid.NewGuid());
        Assert.Equal(OrderStatus.Filled, (await Service(trading).PlaceAsync(secondBid)).Status);
        await riskTx.CommitAsync();

        const string administrator = "risk-test-block-client";
        await using var admin = database.CreateDbContext(administrator);
        var secondUserId = owners[seed.SecondWalletId];
        var client = await admin.Users.SingleAsync(x => x.Id == secondUserId);
        client.Block(Now);
        var block = admin.SaveChangesAsync();
        try
        {
            Assert.True(await WaitForDatabaseWaitAsync(database.ConnectionString, administrator, "Lock", null));
        }
        finally
        {
            await tradingTx.CommitAsync();
            await block;
        }

        await using var verify = database.CreateDbContext();
        var denied = await Assert.ThrowsAsync<DomainException>(() => Service(verify).PlaceAsync(secondBid with { ClientOrderId = Guid.NewGuid() }));
        Assert.Contains("blocked", denied.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, await verify.Orders.CountAsync(x => x.MarketId == seed.MarketId));
        await AssertBalancedJournalsAsync(verify);
    }

    [Fact]
    public async Task Risk_monitor_locks_new_alert_users_in_order_across_rules_and_pages()
    {
        await using var database = await RaceDatabase.TryCreateAsync();
        if (database is null) return;
        await using var setup = database.CreateDbContext();
        foreach (var rule in await setup.ClientRiskRules.ToArrayAsync())
            rule.Configure(2, rule.Code is "shared_ip" or "shared_device", rule.Severity);
        for (var i = 0; i < 202; i++)
        {
            var user = User.RegisterExternal($"risk-page-{i}@example.test", $"Client {i}", Now);
            setup.AddRange(user, WalletAccount.CreateUser(user.Id, Now));
        }
        await setup.SaveChangesAsync();
        var ids = await setup.Users.Where(x => x.Email.StartsWith("risk-page-")).OrderBy(x => x.Id).Select(x => x.Id).ToArrayAsync();
        for (var i = 0; i < ids.Length; i++)
        {
            // The first 200 clients only match by device. The last two only match by IP.
            var ip = i < 200 ? $"198.51.100.{i + 1}" : "192.0.2.1";
            var device = i < 200 ? "first-page-device" : $"device-{i}";
            setup.ClientSessions.Add(ClientSession.Create(ids[i], ip, "Chrome/1", "Password", device, Now));
        }
        await setup.SaveChangesAsync();

        await using var blocker = database.CreateDbContext();
        await using var blockerTx = await blocker.Database.BeginTransactionAsync();
        await blocker.Database.ExecuteSqlInterpolatedAsync($"""SELECT "Id" FROM users WHERE "Id" = {ids[200]} FOR UPDATE""");
        const string evaluator = "risk-test-ordered-pages";
        await using var monitor = database.CreateDbContext(evaluator);
        var evaluation = ClientRiskMonitor.EvaluateAsync(monitor, Now, CancellationToken.None);
        try
        {
            Assert.True(await WaitForDatabaseWaitAsync(database.ConnectionString, evaluator, "Lock", null));
            await using var probe = database.CreateDbContext();
            // The first page is already locked, yet a later client remains free while the monitor waits.
            await probe.Database.ExecuteSqlInterpolatedAsync($"""SELECT "Id" FROM users WHERE "Id" = {ids[201]} FOR UPDATE NOWAIT""");
            var busy = await Assert.ThrowsAsync<PostgresException>(() => probe.Database.ExecuteSqlInterpolatedAsync(
                $"""SELECT "Id" FROM users WHERE "Id" = {ids[199]} FOR UPDATE NOWAIT"""));
            Assert.Equal(PostgresErrorCodes.LockNotAvailable, busy.SqlState);
        }
        finally
        {
            await blockerTx.RollbackAsync();
            await evaluation;
        }
        Assert.Equal(202, await evaluation);
        Assert.Equal(202, await ClientRiskMonitor.EvaluateAsync(monitor, Now.AddMinutes(1), CancellationToken.None));
        Assert.Equal(200, await monitor.ClientRiskAlerts.CountAsync(x => x.RuleCode == "shared_device"));
        Assert.Equal(2, await monitor.ClientRiskAlerts.CountAsync(x => x.RuleCode == "shared_ip"));
    }
}
