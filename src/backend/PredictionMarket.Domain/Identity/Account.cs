using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Identity;

/// <summary>
/// One person's login: email and credentials, shared by every client (<see cref="User"/>) the person holds on the
/// different white labels. An account carries no balance and no trading state; those belong to each client.
/// </summary>
public sealed class Account
{
    public const int MaximumEmailLength = 320;
    public const int MaximumPasswordHashLength = 512;

    private Account() { }

    private Account(Guid id, string email, bool passwordLoginEnabled, DateTimeOffset now)
    {
        Id = id;
        Email = NormalizeEmailDisplay(email);
        NormalizedEmail = Email.ToUpperInvariant();
        PasswordLoginEnabled = passwordLoginEnabled;
        CreatedAt = now;
        UpdatedAt = now;
    }

    public Guid Id { get; private set; }
    public string Email { get; private set; } = string.Empty;
    public string NormalizedEmail { get; private set; } = string.Empty;
    public bool PasswordLoginEnabled { get; private set; }
    public string? PasswordHash { get; private set; }

    /// <summary>A blocked account cannot sign in on any white label. Only the platform super admin sets it.</summary>
    public bool IsBlocked { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public static Account CreateWithPassword(string email, DateTimeOffset now) => new(Guid.NewGuid(), email, true, now);
    public static Account CreateExternal(string email, DateTimeOffset now) => new(Guid.NewGuid(), email, false, now);

    public void SetPasswordHash(string passwordHash, DateTimeOffset now)
    {
        if (!PasswordLoginEnabled)
            throw new DomainException("Password credentials cannot be added to an external-only account without an explicit linking flow.");
        var trimmed = passwordHash?.Trim() ?? string.Empty;
        if (trimmed.Length == 0 || trimmed.Length > MaximumPasswordHashLength)
            throw new DomainException($"passwordHash is required and must not exceed {MaximumPasswordHashLength} characters.");
        PasswordHash = trimmed;
        UpdatedAt = now;
    }

    public void Block(DateTimeOffset now) { IsBlocked = true; UpdatedAt = now; }
    public void Unblock(DateTimeOffset now) { IsBlocked = false; UpdatedAt = now; }

    public static string NormalizeEmailDisplay(string value)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.Length == 0 || trimmed.Length > MaximumEmailLength)
            throw new DomainException($"value is required and must not exceed {MaximumEmailLength} characters.");
        if (!trimmed.Contains('@', StringComparison.Ordinal)) throw new DomainException("Email is invalid.");
        return trimmed;
    }
}
