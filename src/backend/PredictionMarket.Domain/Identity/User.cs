using PredictionMarket.Domain.Branding;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Identity;

/// <summary>
/// One client: a person's presence on exactly one white label. Every wallet, order, position, KYC document,
/// support chat, session and payment references this identity, so a client is the unit a white-label administrator
/// sees and manages.
/// <para>
/// Login credentials live on the <see cref="Account"/>. One account may own a client on several white labels; each
/// of those clients has its own balance and activity. <c>Email</c> and <c>PasswordLoginEnabled</c> are copies of the
/// account values kept for client listings and filters; the account remains their source of truth.
/// </para>
/// </summary>
public sealed class User
{
    private User() { }

    private User(Guid id, Guid accountId, Guid whiteLabelId, string email, string handle, string displayName,
        bool passwordLoginEnabled, DateTimeOffset now)
    {
        if (whiteLabelId == Guid.Empty) throw new DomainException("White label is required.");
        Id = id;
        AccountId = accountId;
        WhiteLabelId = whiteLabelId;
        SetEmail(email);
        PasswordLoginEnabled = passwordLoginEnabled;
        Role = UserRole.User;
        CreatedAt = now;
        UpdatedAt = now;
        Profile = UserProfile.Create(id, whiteLabelId, handle, displayName, now);
    }

    public Guid Id { get; private set; }

    /// <summary>The login account that owns this client. Immutable.</summary>
    public Guid AccountId { get; private set; }

    /// <summary>The white label this client registered on. Immutable: a client never moves between white labels.</summary>
    public Guid WhiteLabelId { get; private set; }

    public string Email { get; private set; } = string.Empty;
    public string NormalizedEmail { get; private set; } = string.Empty;
    public bool PasswordLoginEnabled { get; private set; }

    /// <summary>
    /// Legacy role. Administrators are separate <c>admin_accounts</c> since ADR 0004; a client row keeps the role it
    /// had so historical statistics that exclude former administrator rows stay stable.
    /// </summary>
    public UserRole Role { get; private set; }
    public bool IsSuperAdmin { get; private set; }
    public bool IsBlocked { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public UserProfile Profile { get; private set; } = null!;

    /// <summary>
    /// The owning account when it was created together with this client or explicitly loaded. Persistence of a new
    /// client created by <see cref="Register(string,string,string,DateTimeOffset)"/> inserts the account through this
    /// navigation.
    /// </summary>
    public Account? Account { get; private set; }

    /// <summary>A new account and its first client on the platform white label.</summary>
    public static User Register(string email, string handle, string displayName, DateTimeOffset now) =>
        RegisterNew(Account.CreateWithPassword(email, now), WhiteLabel.PlatformId, handle, displayName, now);

    public static User Register(string email, string displayName, DateTimeOffset now)
    {
        var account = Account.CreateWithPassword(email, now);
        return RegisterNew(account, WhiteLabel.PlatformId, GeneratedHandle(account.Id), displayName, now);
    }

    public static User RegisterExternal(string email, string displayName, DateTimeOffset now)
    {
        var account = Account.CreateExternal(email, now);
        return RegisterNew(account, WhiteLabel.PlatformId, GeneratedHandle(account.Id), displayName, now);
    }

    /// <summary>A new account and its first client on the given white label.</summary>
    public static User RegisterNew(Account account, Guid whiteLabelId, string handle, string displayName, DateTimeOffset now)
    {
        // The first client of a new account reuses the account identifier. That keeps the upgrade backfill (one
        // account per historical client, with the same ID) and freshly registered accounts in the same shape.
        var user = new User(account.Id, account.Id, whiteLabelId, account.Email, handle, displayName,
            account.PasswordLoginEnabled, now)
        { Account = account };
        return user;
    }

    /// <summary>
    /// A further client of an existing account on another white label. The account is referenced by ID only, so an
    /// untracked account instance is never inserted a second time.
    /// </summary>
    public static User JoinWhiteLabel(Account account, Guid whiteLabelId, string handle, string displayName, DateTimeOffset now) =>
        new(Guid.NewGuid(), account.Id, whiteLabelId, account.Email, handle, displayName, account.PasswordLoginEnabled, now);

    public static string GeneratedHandle(Guid id) => $"user_{id:N}"[..24];

    /// <summary>Sets the password of the owning account created together with this client.</summary>
    public void SetPasswordHash(string passwordHash, DateTimeOffset now)
    {
        if (Account is null)
            throw new DomainException("The owning account must be loaded to change credentials.");
        Account.SetPasswordHash(passwordHash, now);
        UpdatedAt = now;
    }

    public void Block(DateTimeOffset now) { IsBlocked = true; UpdatedAt = now; }
    public void Unblock(DateTimeOffset now) { IsBlocked = false; UpdatedAt = now; }

    private void SetEmail(string value)
    {
        Email = Account.NormalizeEmailDisplay(value);
        NormalizedEmail = Email.ToUpperInvariant();
    }
}

public sealed class UserProfile
{
    private UserProfile() { }

    private UserProfile(Guid userId, Guid whiteLabelId, string handle, string displayName, DateTimeOffset now)
    {
        UserId = userId;
        WhiteLabelId = whiteLabelId;
        Handle = NormalizeHandle(handle);
        ChangeDisplayName(displayName, now);
        CreatedAt = now;
    }

    public Guid UserId { get; private set; }

    /// <summary>Copy of the client's white label: a handle is unique within one white label.</summary>
    public Guid WhiteLabelId { get; private set; }
    public string Handle { get; private set; } = string.Empty;
    public string DisplayName { get; private set; } = string.Empty;
    public string? AvatarUrl { get; private set; }
    public string? Bio { get; private set; }
    public bool IsPublic { get; private set; } = true;
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    internal static UserProfile Create(Guid userId, Guid whiteLabelId, string handle, string displayName, DateTimeOffset now) =>
        new(userId, whiteLabelId, handle, displayName, now);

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
