using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Identity;

public sealed class UserExternalLogin
{
    private UserExternalLogin() { }

    private UserExternalLogin(Guid userId, string provider, string providerSubject, DateTimeOffset now)
    {
        if (userId == Guid.Empty) throw new DomainException("User ID is required.");
        UserId = userId;
        Provider = Require(provider, nameof(provider), 50);
        ProviderSubject = Require(providerSubject, nameof(providerSubject), 255);
        CreatedAt = now;
    }

    public Guid UserId { get; private set; }
    public string Provider { get; private set; } = string.Empty;
    public string ProviderSubject { get; private set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; private set; }

    public static UserExternalLogin Create(Guid userId, string provider, string providerSubject, DateTimeOffset now) =>
        new(userId, provider, providerSubject, now);

    private static string Require(string value, string name, int maxLength)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.Length == 0 || trimmed.Length > maxLength)
            throw new DomainException($"{name} is required and must not exceed {maxLength} characters.");
        return trimmed;
    }
}
