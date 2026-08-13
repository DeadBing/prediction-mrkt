namespace PredictionMarket.Infrastructure.Automation;

/// <summary>Shared, side-effect-free policy for the Worker's persisted subscription-health lease.</summary>
public static class ReferenceSubscriptionHealthPolicy
{
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(3);
    public static readonly TimeSpan ShutdownWriteTimeout = TimeSpan.FromSeconds(5);

    public static bool ShouldRefresh(
        bool connected,
        int pendingSymbolCount,
        DateTimeOffset? lastAttemptedAt,
        DateTimeOffset receivedAt) =>
        connected && pendingSymbolCount == 0 &&
        (lastAttemptedAt is not { } last || receivedAt - last >= RefreshInterval);

    public static string RedactFailureReason(string? value, string? apiKey)
    {
        if (string.IsNullOrEmpty(value) || string.IsNullOrEmpty(apiKey)) return value ?? string.Empty;
        return value
            .Replace(apiKey, "[redacted]", StringComparison.Ordinal)
            .Replace(Uri.EscapeDataString(apiKey), "[redacted]", StringComparison.Ordinal);
    }
}
