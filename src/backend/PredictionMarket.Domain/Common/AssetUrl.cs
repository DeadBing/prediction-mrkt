namespace PredictionMarket.Domain.Common;

public static class AssetUrl
{
    public static bool IsAllowed(string value)
    {
        if (value.Contains('\\') || value.Any(char.IsControl)) return false;
        if (value.StartsWith('/'))
        {
            var path = value.Split('?', 2)[0];
            return !path.StartsWith("//", StringComparison.Ordinal) && !path.Contains('%') && !path.Split('/').Contains("..") &&
                (!path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/api/media/", StringComparison.Ordinal)) &&
                Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".webp" or ".svg" or ".avif" or ".ico" or ".gif";
        }
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
            uri.Host.Length > 0 && uri.UserInfo.Length == 0;
    }
}
