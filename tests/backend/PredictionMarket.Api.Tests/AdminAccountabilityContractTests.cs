using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api.Tests;

public sealed class AdminAccountabilityContractTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("    ")]
    [InlineData("abc")]
    [InlineData("-----")]
    public void Human_readable_reason_is_required(string? value)
    {
        Assert.False(AdminActionAudit.TryNormalizeReason(value, out _));
    }

    [Fact]
    public void Reason_is_trimmed_and_bounded()
    {
        Assert.True(AdminActionAudit.TryNormalizeReason("  Проверен первичный источник  ", out var reason));
        Assert.Equal("Проверен первичный источник", reason);
        Assert.False(AdminActionAudit.TryNormalizeReason(new string('a', AdminActionAudit.MaxReasonLength + 1), out _));
    }

    [Fact]
    public void Lifecycle_audit_payload_is_durable_system_data_with_a_camel_case_contract()
    {
        var actorId = Guid.NewGuid();
        var marketId = Guid.NewGuid();
        var timestamp = new DateTimeOffset(2026, 8, 11, 9, 15, 0, TimeSpan.Zero);

        var message = AdminActionAudit.MarketLifecycle(actorId, marketId, "schedule", MarketStatus.Draft,
            MarketStatus.Scheduled, "Правила и источник проверены", timestamp);
        using var json = JsonDocument.Parse(message.PayloadJson);
        var root = json.RootElement;

        Assert.Equal("admin.market-lifecycle-action", message.Type);
        Assert.Equal(OutboxAudience.System, message.Audience);
        Assert.Null(message.MarketId);
        Assert.Equal(["actorId", "entityType", "entityId", "action", "reason", "before", "after", "timestamp"],
            root.EnumerateObject().Select(property => property.Name).ToArray());
        Assert.Equal(actorId, root.GetProperty("actorId").GetGuid());
        Assert.Equal("market", root.GetProperty("entityType").GetString());
        Assert.Equal(marketId, root.GetProperty("entityId").GetGuid());
        Assert.Equal("schedule", root.GetProperty("action").GetString());
        Assert.Equal("Правила и источник проверены", root.GetProperty("reason").GetString());
        Assert.Equal("Draft", root.GetProperty("before").GetString());
        Assert.Equal("Scheduled", root.GetProperty("after").GetString());
        Assert.Equal(timestamp, root.GetProperty("timestamp").GetDateTimeOffset());
        Assert.False(root.TryGetProperty("ActorId", out _));
    }

    [Fact]
    public void User_access_audit_records_actor_reason_and_before_after_state()
    {
        var actorId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var timestamp = new DateTimeOffset(2026, 8, 11, 9, 20, 0, TimeSpan.Zero);

        var message = AdminActionAudit.UserAccess(actorId, userId, "block", false, true,
            "Подтверждённый запрос службы поддержки", timestamp);
        using var json = JsonDocument.Parse(message.PayloadJson);
        var root = json.RootElement;

        Assert.Equal("admin.user-access-action", message.Type);
        Assert.Equal(actorId, root.GetProperty("actorId").GetGuid());
        Assert.Equal(userId, root.GetProperty("entityId").GetGuid());
        Assert.Equal("block", root.GetProperty("action").GetString());
        Assert.Equal("active", root.GetProperty("before").GetString());
        Assert.Equal("blocked", root.GetProperty("after").GetString());
        Assert.Equal("Подтверждённый запрос службы поддержки", root.GetProperty("reason").GetString());
    }
    [Fact]
    public async Task Admin_close_expires_remainders_before_completing_market()
    {
        var now = new DateTimeOffset(2026, 8, 12, 12, 0, 0, TimeSpan.Zero);
        await using var db = new PredictionMarketDbContext(
            new DbContextOptionsBuilder<PredictionMarketDbContext>()
                .UseInMemoryDatabase($"admin-close-{Guid.NewGuid():N}").Options);
        var market = Market.Create(Guid.NewGuid(), "admin-close", "Admin close", "Immutable rules",
            MarketTemplate.ManualBinary, now.AddHours(-2), now.AddHours(1), now.AddHours(-3));
        var outcome = market.AddOutcome("yes", "Yes", 5_000, 0);
        market.AddOutcome("no", "No", 5_000, 1);
        market.Open(now.AddHours(-1));
        var order = Order.Create(Guid.NewGuid(), market.Id, outcome.Id, OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4_000, 2, Guid.NewGuid(), 1, now.AddMinutes(-10));
        db.AddRange(market, order);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var result = await AdminEndpoints.CloseMarketAsync(market.Id, Guid.NewGuid(),
            "Manual close requested by operations", db, new ExpiringOrderCommands(db, now),
            new FixedTimeProvider(now), CancellationToken.None);

        Assert.True(result.Changed);
        Assert.Equal(1, result.OrdersExpired);
        Assert.Equal(MarketStatus.Closed, (await db.Markets.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(OrderStatus.Expired, (await db.Orders.AsNoTracking().SingleAsync()).Status);
        var outbox = await db.OutboxMessages.AsNoTracking().ToListAsync();
        Assert.Contains(outbox, x => x.Type == "market.lifecycle-changed");
        Assert.Contains(outbox, x => x.Type == "admin.market-lifecycle-action");
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class ExpiringOrderCommands(PredictionMarketDbContext db, DateTimeOffset now) : IOrderCommandService
    {
        public Task<PlaceOrderResult> PlaceAsync(PlaceOrderCommand command, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<CancelOrderResult?> CancelAsync(Guid accountId, Guid orderId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Admin close must not use user cancellation.");

        public async Task<CancelOrderResult?> ExpireAsync(
            Guid accountId,
            Guid orderId,
            CancellationToken cancellationToken = default)
        {
            var order = await db.Orders.SingleOrDefaultAsync(
                x => x.Id == orderId && x.AccountId == accountId, cancellationToken);
            if (order is null) return null;
            order.Expire(now);
            await db.SaveChangesAsync(cancellationToken);
            return new CancelOrderResult(order.Id, order.Status, 0, 0);
        }
    }
}
