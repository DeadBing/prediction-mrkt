using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Resolution;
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

    [Fact]
    public async Task Admin_close_cannot_end_hourly_observation_before_expected_resolution_boundary()
    {
        var expectedResolutionAt = new DateTimeOffset(2026, 8, 12, 13, 0, 0, TimeSpan.Zero);
        var opensAt = expectedResolutionAt.AddHours(-1);
        await using var db = CreateDb("admin-hourly-close-boundary");
        var market = Market.Create(Guid.NewGuid(), "admin-hourly-close-boundary", "Hourly market",
            "Immutable hourly rules", MarketTemplate.PriceDirection, opensAt, expectedResolutionAt,
            opensAt.AddHours(-1), opensAt.AddMinutes(42));
        market.ConfigureBinance("BTC-USDT", "1h", expectedResolutionAt, 118_500m);
        var outcome = market.AddOutcome("up", "UP", 5_000, 0);
        market.AddOutcome("down", "NOT_UP", 5_000, 1);
        market.Open(opensAt);
        var order = Order.Create(Guid.NewGuid(), market.Id, outcome.Id, OrderSide.Buy,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4_000, 2, Guid.NewGuid(), 1,
            opensAt.AddMinutes(10));
        db.AddRange(market, order);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var before = await AdminEndpoints.CloseMarketAsync(market.Id, Guid.NewGuid(),
            "Attempted close during observation", db,
            new ExpiringOrderCommands(db, expectedResolutionAt.AddTicks(-1)),
            new FixedTimeProvider(expectedResolutionAt.AddTicks(-1)), CancellationToken.None);

        Assert.False(before.Changed);
        Assert.Equal(expectedResolutionAt, before.ExpectedResolutionAt);
        Assert.Equal(MarketStatus.Open, (await db.Markets.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(OrderStatus.Open, (await db.Orders.AsNoTracking().SingleAsync()).Status);

        var atBoundary = await AdminEndpoints.CloseMarketAsync(market.Id, Guid.NewGuid(),
            "Close after observation completed", db,
            new ExpiringOrderCommands(db, expectedResolutionAt),
            new FixedTimeProvider(expectedResolutionAt), CancellationToken.None);

        Assert.True(atBoundary.Changed);
        Assert.Null(atBoundary.ExpectedResolutionAt);
        Assert.Equal(MarketStatus.Closed, (await db.Markets.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(OrderStatus.Expired, (await db.Orders.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]
    public async Task Resolution_preview_is_blocked_until_the_expected_resolution_boundary()
    {
        var expectedResolutionAt = new DateTimeOffset(2026, 8, 12, 13, 0, 0, TimeSpan.Zero);
        await using var db = CreateDb("admin-resolution-preview");
        var (market, winner) = CreateClosedHourlyMarket(expectedResolutionAt);
        db.Markets.Add(market);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var request = new ResolutionPreviewRequest(winner.Id, false, "{\"source\":\"binance\"}",
            "https://example.test/hourly-result");

        var before = await AdminEndpoints.PreviewResolutionAsync(market.Id, request, db, Guid.NewGuid(),
            expectedResolutionAt.AddTicks(-1), CancellationToken.None);

        AssertResult(before, StatusCodes.Status409Conflict, "resolution_not_due");
        Assert.Empty(await db.MarketResolutions.AsNoTracking().ToListAsync());

        var atBoundary = await AdminEndpoints.PreviewResolutionAsync(market.Id, request, db, Guid.NewGuid(),
            expectedResolutionAt, CancellationToken.None);

        AssertResult(atBoundary, StatusCodes.Status200OK);
        Assert.Single(await db.MarketResolutions.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task Resolution_confirmation_is_blocked_until_the_expected_resolution_boundary()
    {
        var expectedResolutionAt = new DateTimeOffset(2026, 8, 12, 14, 0, 0, TimeSpan.Zero);
        await using var db = CreateDb("admin-resolution-confirm");
        var (market, winner) = CreateClosedHourlyMarket(expectedResolutionAt);
        var loser = market.Outcomes.Single(x => x.Id != winner.Id);
        var proposingAdminId = Guid.NewGuid();
        var resolution = MarketResolution.Propose(market.Id, ResolutionMethod.Manual, winner.Id, proposingAdminId,
            "{\"source\":\"official\"}", "https://example.test/hourly-result", expectedResolutionAt.AddMinutes(-10));
        resolution.AddPayout(winner.Id, MarketConstants.PayoutAtoms);
        resolution.AddPayout(loser.Id, 0);
        db.AddRange(market, resolution);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var confirmingAdminId = Guid.NewGuid();

        var before = await AdminEndpoints.ConfirmResolutionAsync(resolution.Id, db, confirmingAdminId,
            expectedResolutionAt.AddTicks(-1), CancellationToken.None);

        AssertResult(before, StatusCodes.Status409Conflict, "resolution_not_due");
        Assert.Equal(ResolutionStatus.Proposed,
            (await db.MarketResolutions.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(MarketStatus.Closed, (await db.Markets.AsNoTracking().SingleAsync()).Status);

        var atBoundary = await AdminEndpoints.ConfirmResolutionAsync(resolution.Id, db, confirmingAdminId,
            expectedResolutionAt, CancellationToken.None);

        AssertResult(atBoundary, StatusCodes.Status200OK);
        Assert.Equal(ResolutionStatus.Confirmed,
            (await db.MarketResolutions.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(MarketStatus.Resolving, (await db.Markets.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]
    public async Task Generic_market_without_expected_resolution_keeps_manual_resolution_workflow()
    {
        var now = new DateTimeOffset(2026, 8, 12, 15, 0, 0, TimeSpan.Zero);
        await using var db = CreateDb("admin-generic-resolution");
        var market = Market.Create(Guid.NewGuid(), "generic-resolution", "Generic resolution", "Immutable public rules",
            MarketTemplate.ManualBinary, now.AddHours(-1), now.AddHours(1), now.AddHours(-2));
        var winner = market.AddOutcome("yes", "Yes", 5_000, 0);
        market.AddOutcome("no", "No", 5_000, 1);
        market.Open(now.AddMinutes(-30));
        market.BeginClosing(now);
        market.CompleteClosing(now);
        db.Markets.Add(market);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var preview = await AdminEndpoints.PreviewResolutionAsync(market.Id,
            new ResolutionPreviewRequest(winner.Id, false, "{\"source\":\"official\"}", "https://example.test/result"),
            db, Guid.NewGuid(), now, CancellationToken.None);
        AssertResult(preview, StatusCodes.Status200OK);
        var resolution = await db.MarketResolutions.AsNoTracking().SingleAsync();

        var confirmation = await AdminEndpoints.ConfirmResolutionAsync(resolution.Id, db, Guid.NewGuid(), now,
            CancellationToken.None);

        AssertResult(confirmation, StatusCodes.Status200OK);
        Assert.Equal(MarketStatus.Resolving, (await db.Markets.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]
    public async Task Suspend_and_resume_re_read_the_market_under_the_trading_lock()
    {
        var now = new DateTimeOffset(2026, 8, 12, 16, 0, 0, TimeSpan.Zero);
        await using var db = CreateDb("admin-halt");
        var market = Market.Create(Guid.NewGuid(), "admin-halt", "Admin halt", "Immutable public rules",
            MarketTemplate.ManualBinary, now.AddHours(-1), now.AddHours(2), now.AddHours(-2));
        market.AddOutcome("yes", "Yes", 5_000, 0);
        market.AddOutcome("no", "No", 5_000, 1);
        market.Open(now.AddMinutes(-10));
        db.Markets.Add(market);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var actorId = Guid.NewGuid();
        var clock = new FixedTimeProvider(now);

        var suspended = await AdminEndpoints.ApplyMarketHaltAsync(market.Id, "suspend", actorId,
            "Источник временно недоступен", db, clock, CancellationToken.None);
        AssertResult(suspended, StatusCodes.Status200OK);
        Assert.Equal(MarketStatus.Suspended, (await db.Markets.AsNoTracking().SingleAsync()).Status);

        var suspendAgain = await AdminEndpoints.ApplyMarketHaltAsync(market.Id, "suspend", actorId,
            "Повторная приостановка уже остановленного рынка", db, clock, CancellationToken.None);
        AssertResult(suspendAgain, StatusCodes.Status200OK);

        var resumed = await AdminEndpoints.ApplyMarketHaltAsync(market.Id, "resume", actorId,
            "Источник снова доступен", db, clock, CancellationToken.None);
        AssertResult(resumed, StatusCodes.Status200OK);
        Assert.Equal(MarketStatus.Open, (await db.Markets.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]
    public async Task Resume_cannot_reopen_a_closed_market()
    {
        var now = new DateTimeOffset(2026, 8, 12, 16, 30, 0, TimeSpan.Zero);
        await using var db = CreateDb("admin-resume-closed");
        var market = Market.Create(Guid.NewGuid(), "admin-resume-closed", "Closed halt", "Immutable public rules",
            MarketTemplate.ManualBinary, now.AddHours(-2), now.AddHours(1), now.AddHours(-3));
        market.AddOutcome("yes", "Yes", 5_000, 0);
        market.AddOutcome("no", "No", 5_000, 1);
        market.Open(now.AddHours(-1));
        market.BeginClosing(now);
        market.CompleteClosing(now);
        db.Markets.Add(market);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var resumed = await AdminEndpoints.ApplyMarketHaltAsync(market.Id, "resume", Guid.NewGuid(),
            "Попытка открыть уже закрытый рынок", db, new FixedTimeProvider(now), CancellationToken.None);

        AssertResult(resumed, StatusCodes.Status409Conflict, "market_cannot_resume");
        Assert.Equal(MarketStatus.Closed, (await db.Markets.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]
    public async Task Suspend_cannot_halt_a_closed_market()
    {
        var now = new DateTimeOffset(2026, 8, 12, 16, 45, 0, TimeSpan.Zero);
        await using var db = CreateDb("admin-suspend-closed");
        var market = Market.Create(Guid.NewGuid(), "admin-suspend-closed", "Closed halt", "Immutable public rules",
            MarketTemplate.ManualBinary, now.AddHours(-2), now.AddHours(1), now.AddHours(-3));
        market.AddOutcome("yes", "Yes", 5_000, 0);
        market.AddOutcome("no", "No", 5_000, 1);
        market.Open(now.AddHours(-1));
        market.BeginClosing(now);
        market.CompleteClosing(now);
        db.Markets.Add(market);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var suspended = await AdminEndpoints.ApplyMarketHaltAsync(market.Id, "suspend", Guid.NewGuid(),
            "Попытка остановить уже закрытый рынок", db, new FixedTimeProvider(now), CancellationToken.None);

        AssertResult(suspended, StatusCodes.Status409Conflict, "market_cannot_suspend");
        Assert.Equal(MarketStatus.Closed, (await db.Markets.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]
    public async Task Duplicate_resolution_preview_returns_conflict_instead_of_a_second_row()
    {
        var now = new DateTimeOffset(2026, 8, 12, 17, 0, 0, TimeSpan.Zero);
        await using var db = CreateDb("admin-duplicate-preview");
        var market = Market.Create(Guid.NewGuid(), "admin-duplicate-preview", "Duplicate preview",
            "Immutable public rules", MarketTemplate.ManualBinary, now.AddHours(-1), now.AddHours(1), now.AddHours(-2));
        var winner = market.AddOutcome("yes", "Yes", 5_000, 0);
        market.AddOutcome("no", "No", 5_000, 1);
        market.Open(now.AddMinutes(-30));
        market.BeginClosing(now);
        market.CompleteClosing(now);
        db.Markets.Add(market);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var request = new ResolutionPreviewRequest(winner.Id, false, "{\"source\":\"official\"}",
            "https://example.test/result");

        var first = await AdminEndpoints.PreviewResolutionAsync(market.Id, request, db, Guid.NewGuid(), now,
            CancellationToken.None);
        var second = await AdminEndpoints.PreviewResolutionAsync(market.Id, request, db, Guid.NewGuid(), now,
            CancellationToken.None);

        AssertResult(first, StatusCodes.Status200OK);
        AssertResult(second, StatusCodes.Status409Conflict, "resolution_already_exists");
        Assert.Single(await db.MarketResolutions.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task Confirm_is_idempotent_after_the_first_successful_confirmation()
    {
        var now = new DateTimeOffset(2026, 8, 12, 17, 30, 0, TimeSpan.Zero);
        await using var db = CreateDb("admin-confirm-idempotent");
        var market = Market.Create(Guid.NewGuid(), "admin-confirm-idempotent", "Idempotent confirm",
            "Immutable public rules", MarketTemplate.ManualBinary, now.AddHours(-1), now.AddHours(1), now.AddHours(-2));
        var winner = market.AddOutcome("yes", "Yes", 5_000, 0);
        market.AddOutcome("no", "No", 5_000, 1);
        market.Open(now.AddMinutes(-30));
        market.BeginClosing(now);
        market.CompleteClosing(now);
        db.Markets.Add(market);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var proposingAdminId = Guid.NewGuid();
        var preview = await AdminEndpoints.PreviewResolutionAsync(market.Id,
            new ResolutionPreviewRequest(winner.Id, false, "{\"source\":\"official\"}", "https://example.test/result"),
            db, proposingAdminId, now, CancellationToken.None);
        AssertResult(preview, StatusCodes.Status200OK);
        var resolution = await db.MarketResolutions.AsNoTracking().SingleAsync();
        var confirmingAdminId = Guid.NewGuid();

        var first = await AdminEndpoints.ConfirmResolutionAsync(resolution.Id, db, confirmingAdminId, now,
            CancellationToken.None);
        var second = await AdminEndpoints.ConfirmResolutionAsync(resolution.Id, db, confirmingAdminId, now,
            CancellationToken.None);
        var proposerRetry = await AdminEndpoints.ConfirmResolutionAsync(resolution.Id, db, proposingAdminId, now,
            CancellationToken.None);

        AssertResult(first, StatusCodes.Status200OK);
        AssertResult(second, StatusCodes.Status200OK);
        AssertResult(proposerRetry, StatusCodes.Status200OK);
        Assert.Equal(ResolutionStatus.Confirmed, (await db.MarketResolutions.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(MarketStatus.Resolving, (await db.Markets.AsNoTracking().SingleAsync()).Status);
    }

    private static PredictionMarketDbContext CreateDb(string prefix) => new(
        new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"{prefix}-{Guid.NewGuid():N}").Options);

    private static (Market Market, Outcome Winner) CreateClosedHourlyMarket(DateTimeOffset expectedResolutionAt)
    {
        var opensAt = expectedResolutionAt.AddHours(-1);
        var tradingClosesAt = opensAt.AddMinutes(42);
        var market = Market.Create(Guid.NewGuid(), $"hourly-resolution-{Guid.NewGuid():N}", "Hourly resolution",
            "Immutable hourly public rules", MarketTemplate.PriceDirection, opensAt, expectedResolutionAt,
            opensAt.AddHours(-1), tradingClosesAt);
        market.ConfigureBinance("BTC-USDT", "1h", expectedResolutionAt, 118_500m);
        var winner = market.AddOutcome("up", "UP", 5_000, 0);
        market.AddOutcome("down", "NOT_UP", 5_000, 1);
        market.Open(opensAt);
        market.BeginClosing(tradingClosesAt);
        market.CompleteClosing(tradingClosesAt);
        return (market, winner);
    }

    private static void AssertResult(IResult result, int expectedStatus, string? expectedError = null)
    {
        Assert.Equal(expectedStatus, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        if (expectedError is null) return;
        var value = Assert.IsAssignableFrom<IValueHttpResult>(result).Value;
        Assert.Equal(expectedError, JsonSerializer.SerializeToElement(value).GetProperty("error").GetString());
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
