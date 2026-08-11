using System.Text.Json;
using PredictionMarket.Domain.Common;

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
}
