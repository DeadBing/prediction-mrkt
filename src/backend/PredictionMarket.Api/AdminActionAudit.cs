using System.Text.Json;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Integration;

namespace PredictionMarket.Api;

internal static class AdminActionAudit
{
    internal const int MaxReasonLength = 500;

    internal static bool TryNormalizeReason(string? value, out string reason)
    {
        reason = value?.Trim() ?? string.Empty;
        return reason.Length is >= 5 and <= MaxReasonLength && reason.Count(char.IsLetterOrDigit) >= 3;
    }

    internal static OutboxMessage MarketLifecycle(
        Guid actorId,
        Guid marketId,
        string action,
        MarketStatus before,
        MarketStatus after,
        string reason,
        DateTimeOffset timestamp) =>
        Create("admin.market-lifecycle-action", actorId, "market", marketId, action,
            before.ToString(), after.ToString(), reason, timestamp);

    internal static OutboxMessage UserAccess(
        Guid actorId,
        Guid userId,
        string action,
        bool beforeBlocked,
        bool afterBlocked,
        string reason,
        DateTimeOffset timestamp) =>
        Create("admin.user-access-action", actorId, "user", userId, action,
            beforeBlocked ? "blocked" : "active", afterBlocked ? "blocked" : "active", reason, timestamp);

    internal static OutboxMessage UserPromotion(Guid actorId, Guid userId, string reason, DateTimeOffset timestamp) =>
        Create("admin.user-role-action", actorId, "user", userId, "promote-admin",
            nameof(UserRole.User), nameof(UserRole.Admin), reason, timestamp);

    internal static OutboxMessage Administration(Guid actorId, string entityType, Guid entityId, string action,
        string before, string after, DateTimeOffset timestamp) =>
        Create("admin.administration-action", actorId, entityType, entityId, action, before, after,
            "Administrator management", timestamp);

    internal static OutboxMessage WhiteLabelAccess(Guid actorId, Guid whiteLabelId, string action, string before, string after,
        DateTimeOffset timestamp) =>
        Create("admin.white-label-access-action", actorId, "white-label", whiteLabelId, action, before, after,
            "White label catalog access", timestamp);

    internal static AdminAuditMetadata? ReadMetadata(string payloadJson)
    {
        try
        {
            using var document = JsonDocument.Parse(payloadJson);
            var root = document.RootElement;
            if (!root.TryGetProperty("actorId", out var actorProperty) || !actorProperty.TryGetGuid(out var actorId) ||
                !root.TryGetProperty("entityType", out var entityTypeProperty) ||
                !root.TryGetProperty("entityId", out var entityIdProperty) ||
                !root.TryGetProperty("action", out var actionProperty) ||
                !root.TryGetProperty("reason", out var reasonProperty) ||
                !root.TryGetProperty("before", out var beforeProperty) ||
                !root.TryGetProperty("after", out var afterProperty))
                return null;

            var entityType = entityTypeProperty.GetString();
            var entityId = entityIdProperty.GetString();
            var action = actionProperty.GetString();
            var reason = reasonProperty.GetString();
            var before = beforeProperty.GetString();
            var after = afterProperty.GetString();
            if (string.IsNullOrWhiteSpace(entityType) || string.IsNullOrWhiteSpace(entityId) ||
                string.IsNullOrWhiteSpace(action) || string.IsNullOrWhiteSpace(reason) ||
                string.IsNullOrWhiteSpace(before) || string.IsNullOrWhiteSpace(after))
                return null;

            return new AdminAuditMetadata(actorId, entityType, entityId, action, reason, before, after);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static OutboxMessage Create(
        string eventType,
        Guid actorId,
        string entityType,
        Guid entityId,
        string action,
        string before,
        string after,
        string reason,
        DateTimeOffset timestamp) =>
        OutboxMessage.CreateSystem(eventType, JsonSerializer.Serialize(new
        {
            actorId,
            entityType,
            entityId,
            action,
            reason,
            before,
            after,
            timestamp
        }), timestamp);
}

internal sealed record AdminAuditMetadata(
    Guid ActorId,
    string EntityType,
    string EntityId,
    string Action,
    string Reason,
    string Before,
    string After);
