namespace PredictionMarket.Api;

internal sealed class GoogleAuthSettings
{
    private GoogleAuthSettings(bool enabled, string? clientId, string? clientSecret, Uri? publicOrigin)
    {
        Enabled = enabled;
        ClientId = clientId;
        ClientSecret = clientSecret;
        PublicOrigin = publicOrigin;
    }

    public bool Enabled { get; }
    public string? ClientId { get; }
    public string? ClientSecret { get; }
    public Uri? PublicOrigin { get; }

    public static GoogleAuthSettings FromConfiguration(IConfiguration configuration)
    {
        var clientId = NullIfWhiteSpace(configuration["Auth:Google:ClientId"]);
        var clientSecret = NullIfWhiteSpace(configuration["Auth:Google:ClientSecret"]);
        if ((clientId is null) != (clientSecret is null))
            throw new InvalidOperationException("Auth:Google:ClientId and Auth:Google:ClientSecret must either both be set or both be empty.");

        if (clientId is null)
            return new GoogleAuthSettings(false, null, null, null);

        var rawPublicUrl = NullIfWhiteSpace(configuration["Auth:PublicUrl"])
            ?? throw new InvalidOperationException("Auth:PublicUrl is required when Google authentication is enabled.");
        if (!Uri.TryCreate(rawPublicUrl, UriKind.Absolute, out var publicOrigin) ||
            (publicOrigin.Scheme != Uri.UriSchemeHttp && publicOrigin.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(publicOrigin.UserInfo) ||
            !string.IsNullOrEmpty(publicOrigin.Query) ||
            !string.IsNullOrEmpty(publicOrigin.Fragment) ||
            publicOrigin.AbsolutePath != "/")
        {
            throw new InvalidOperationException("Auth:PublicUrl must be an absolute HTTP(S) origin without credentials, path, query or fragment.");
        }

        if (publicOrigin.Scheme == Uri.UriSchemeHttp && !publicOrigin.IsLoopback)
            throw new InvalidOperationException("Auth:PublicUrl must use HTTPS unless it is a loopback development origin.");

        return new GoogleAuthSettings(true, clientId, clientSecret, publicOrigin);
    }

    public void ApplyPublicOrigin(HttpContext context)
    {
        if (PublicOrigin is null) return;
        context.Request.Scheme = PublicOrigin.Scheme;
        context.Request.Host = new HostString(PublicOrigin.Authority);
    }

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
