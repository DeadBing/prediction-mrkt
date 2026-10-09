using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Identity;

public sealed class User
{
    private User() { }

    private User(Guid id, string email, string handle, string displayName, bool passwordLoginEnabled,
        DateTimeOffset now)
    {
        Id = id;
        SetEmail(email);
        PasswordLoginEnabled = passwordLoginEnabled;
        Role = UserRole.User;
        CreatedAt = now;
        UpdatedAt = now;
        Profile = UserProfile.Create(id, handle, displayName, now);
    }

    public Guid Id { get; private set; }
    public string Email { get; private set; } = string.Empty;
    public string NormalizedEmail { get; private set; } = string.Empty;
    public bool PasswordLoginEnabled { get; private set; }
    public string? PasswordHash { get; private set; }
    public UserRole Role { get; private set; }
    public bool IsSuperAdmin { get; private set; }
    public bool IsBlocked { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public UserProfile Profile { get; private set; } = null!;

    public static User Register(string email, string handle, string displayName, DateTimeOffset now) =>
        new(Guid.NewGuid(), email, handle, displayName, true, now);

    public static User Register(string email, string displayName, DateTimeOffset now)
    {
        var id = Guid.NewGuid();
        return new User(id, email, $"user_{id:N}"[..24], displayName, true, now);
    }

    public static User RegisterExternal(string email, string displayName, DateTimeOffset now)
    {
        var id = Guid.NewGuid();
        return new User(id, email, $"user_{id:N}"[..24], displayName, false, now);
    }

    public void SetPasswordHash(string passwordHash, DateTimeOffset now)
    {
        if (!PasswordLoginEnabled)
            throw new DomainException("Password credentials cannot be added to an external-only account without an explicit linking flow.");
        PasswordHash = Require(passwordHash, nameof(passwordHash), 512);
        UpdatedAt = now;
    }

    public void Block(DateTimeOffset now) { IsBlocked = true; UpdatedAt = now; }
    public void Unblock(DateTimeOffset now) { IsBlocked = false; UpdatedAt = now; }
    public void PromoteToAdmin(DateTimeOffset now) { Role = UserRole.Admin; UpdatedAt = now; }
    public void PromoteToSuperAdmin(DateTimeOffset now)
    { Role = UserRole.Admin; IsSuperAdmin = true; UpdatedAt = now; }

    private void SetEmail(string value)
    {
        Email = Require(value, nameof(value), 320).Trim();
        if (!Email.Contains('@', StringComparison.Ordinal)) throw new DomainException("Email is invalid.");
        NormalizedEmail = Email.ToUpperInvariant();
    }

    private static string Require(string value, string name, int maxLength)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.Length == 0 || trimmed.Length > maxLength) throw new DomainException($"{name} is required and must not exceed {maxLength} characters.");
        return trimmed;
    }
}

public sealed class UserProfile
{
    private UserProfile() { }

    private UserProfile(Guid userId, string handle, string displayName, DateTimeOffset now)
    {
        UserId = userId;
        Handle = NormalizeHandle(handle);
        ChangeDisplayName(displayName, now);
        CreatedAt = now;
    }

    public Guid UserId { get; private set; }
    public string Handle { get; private set; } = string.Empty;
    public string DisplayName { get; private set; } = string.Empty;
    public string? AvatarUrl { get; private set; }
    public string? Bio { get; private set; }
    public bool IsPublic { get; private set; } = true;
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    internal static UserProfile Create(Guid userId, string handle, string displayName, DateTimeOffset now) => new(userId, handle, displayName, now);

    public static string NormalizeHandle(string handle)
    {
        var normalized = handle?.Trim().ToLowerInvariant() ?? string.Empty;
        var startsWithAsciiLetterOrDigit = normalized.Length > 0 &&
            (normalized[0] is >= 'a' and <= 'z' or >= '0' and <= '9');
        if (normalized.Length is < 3 or > 24 || !startsWithAsciiLetterOrDigit ||
            normalized.Any(character => character is not (>= 'a' and <= 'z') and not (>= '0' and <= '9') && character != '_'))
            throw new DomainException("Handle must contain 3 to 24 latin letters, digits or underscores and start with a letter or digit.");
        return normalized;
    }

    public void ChangeDisplayName(string displayName, DateTimeOffset now)
    {
        var trimmed = displayName?.Trim() ?? string.Empty;
        if (trimmed.Length is < 2 or > 40) throw new DomainException("Display name must contain 2 to 40 characters.");
        DisplayName = trimmed;
        UpdatedAt = now;
    }

    public void Update(string? bio, string? avatarUrl, bool isPublic, DateTimeOffset now)
    {
        if (bio?.Length > 500) throw new DomainException("Bio must not exceed 500 characters.");
        if (avatarUrl?.Length > 2048) throw new DomainException("Avatar URL is too long.");
        Bio = string.IsNullOrWhiteSpace(bio) ? null : bio.Trim();
        AvatarUrl = string.IsNullOrWhiteSpace(avatarUrl) ? null : avatarUrl.Trim();
        IsPublic = isPublic;
        UpdatedAt = now;
    }
}
