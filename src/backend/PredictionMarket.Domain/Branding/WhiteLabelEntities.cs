using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Branding;

/// <summary>
/// One white-label tenant: the stable identity a request is resolved to and the branding shown to its visitors.
/// <para>
/// Every client (<c>users</c> row) belongs to exactly one white label and every white-label administrator is scoped
/// to one (ADR 0004). Markets, order books, collateral and settlement stay platform-wide; a white label only narrows
/// which of them its site shows.
/// </para>
/// <para>
/// <c>Slug</c> is the stable key configuration and support refer to; <c>Host</c> is the mutable public binding. A
/// tenant may live without a host while it is <c>Draft</c>, but activation requires one, because an active tenant
/// with no host is unreachable. The platform tenant is the exception: it is served by the platform's own routes.
/// </para>
/// </summary>
public sealed class WhiteLabel
{
    /// <summary>
    /// The Premarex platform tenant. Clients who register through the plain platform routes belong to it, and the
    /// platform administrators are scoped to it. The schema upgrade inserts it with this fixed identifier.
    /// </summary>
    public static readonly Guid PlatformId = new("6f1b8c9e-0000-4000-8000-000000000001");
    public const string PlatformSlug = "premarex";
    public const string PlatformName = "Premarex";

    public const int MaximumSlugLength = 63;
    public const int MaximumNameLength = 120;
    public const int MaximumHostLength = 253;
    public const int MaximumUrlLength = 2_048;
    public const int MaximumEmailLength = 320;

    private WhiteLabel() { }

    private WhiteLabel(string slug, string name, string? host, string defaultLocale, Guid? ownerUserId, DateTimeOffset now)
    {
        Id = Guid.NewGuid();
        Slug = NormalizeSlug(slug);
        Name = RequireText(name, "White label name", MaximumNameLength);
        Host = NormalizeHost(host);
        DefaultLocale = NormalizeLocale(defaultLocale);
        OwnerUserId = ownerUserId;
        Status = WhiteLabelStatus.Draft;
        CreatedAt = now;
        UpdatedAt = now;
    }

    public Guid Id { get; private set; }
    public string Slug { get; private set; } = string.Empty;
    public string Name { get; private set; } = string.Empty;
    public string? Host { get; private set; }
    public WhiteLabelStatus Status { get; private set; }

    /// <summary>The tenant serving hosts no other tenant claims. At most one row may hold it.</summary>
    public bool IsDefault { get; private set; }

    /// <summary>
    /// The participant who built this brand in the self-service constructor, or <c>null</c> for a tenant an operator
    /// created directly. It authorises editing an own draft and nothing else: it grants no rights over a served
    /// tenant, and it is not an economic relationship.
    /// </summary>
    public Guid? OwnerUserId { get; private set; }

    public string DefaultLocale { get; private set; } = "ru";
    public string? LogoUrl { get; private set; }
    public string? LogoDarkUrl { get; private set; }
    public string? FaviconUrl { get; private set; }
    public string? SupportEmail { get; private set; }

    /// <summary>
    /// When an operator switched this brand off the site, or <c>null</c> while it is shown. It is independent of
    /// <see cref="Status"/> and of the host: a disabled brand is hidden from every public read, whatever its
    /// publication state, and enabling it restores exactly what was there before.
    /// </summary>
    public DateTimeOffset? DisabledAt { get; private set; }

    public bool IsDisabled => DisabledAt is not null;

    /// <summary>Whether this is the platform tenant. It can be neither suspended nor switched off.</summary>
    public bool IsPlatform => Id == PlatformId;

    /// <summary>
    /// Platform-level permission for this white label to show markets at all. Off hides the whole catalog on its
    /// site; existing positions, cancellation and settlement are unaffected.
    /// </summary>
    public bool MarketsEnabled { get; private set; } = true;

    /// <summary>
    /// A suspended or switched-off white label does not exist for its visitors, clients or administrators: the site
    /// is not served, nobody signs in, and the active orders of its clients are cancelled.
    /// </summary>
    public bool IsDeactivated => Status == WhiteLabelStatus.Suspended || IsDisabled;

    public static bool IsDeactivatedState(WhiteLabelStatus status, DateTimeOffset? disabledAt) =>
        status == WhiteLabelStatus.Suspended || disabledAt is not null;

    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public List<ColorScheme> ColorSchemes { get; private set; } = [];

    public static WhiteLabel Create(string slug, string name, string? host, string defaultLocale, DateTimeOffset now) =>
        new(slug, name, host, defaultLocale, null, now);

    /// <summary>
    /// A brand built by a participant in the constructor. It has no host and stays <c>Draft</c>: a self-service
    /// creation must never be able to start serving a domain, only to be previewed and reviewed.
    /// </summary>
    public static WhiteLabel CreateDraft(string slug, string name, string defaultLocale, Guid ownerUserId, DateTimeOffset now) =>
        new(slug, name, null, defaultLocale, ownerUserId, now);

    /// <summary>
    /// Whether a participant may still change this brand from the constructor. Publication ends that right: an
    /// operator owns a served tenant, and a hostless draft is the only thing self-service may rewrite.
    /// </summary>
    public bool IsEditableBy(Guid userId) => Status == WhiteLabelStatus.Draft && OwnerUserId == userId;

    public void Rename(string name, DateTimeOffset now)
    {
        Name = RequireText(name, "White label name", MaximumNameLength);
        UpdatedAt = now;
    }

    public void SetHost(string? host, DateTimeOffset now)
    {
        var normalized = NormalizeHost(host);
        if (normalized is null && Status != WhiteLabelStatus.Draft && !IsPlatform)
            throw new DomainException("A published white label must keep a host.");
        Host = normalized;
        UpdatedAt = now;
    }

    public void SetBranding(string? logoUrl, string? logoDarkUrl, string? faviconUrl, string? supportEmail, DateTimeOffset now)
    {
        // Every value is validated before the first assignment: a rejected email must not leave a half-applied brand.
        var logo = NormalizeUrl(logoUrl);
        var logoDark = NormalizeUrl(logoDarkUrl);
        var favicon = NormalizeUrl(faviconUrl);
        var email = NormalizeEmail(supportEmail);
        LogoUrl = logo;
        LogoDarkUrl = logoDark;
        FaviconUrl = favicon;
        SupportEmail = email;
        UpdatedAt = now;
    }

    public void SetDefaultLocale(string defaultLocale, DateTimeOffset now)
    {
        DefaultLocale = NormalizeLocale(defaultLocale);
        UpdatedAt = now;
    }

    public void Activate(DateTimeOffset now)
    {
        if (Host is null && !IsPlatform) throw new DomainException("A white label cannot be activated without a host.");
        Status = WhiteLabelStatus.Active;
        UpdatedAt = now;
    }

    public void SetMarketsEnabled(bool enabled, DateTimeOffset now)
    {
        if (IsPlatform && !enabled) throw new DomainException("platform_markets_required");
        MarketsEnabled = enabled;
        UpdatedAt = now;
    }

    public void Suspend(DateTimeOffset now)
    {
        if (IsPlatform) throw new DomainException("The platform white label cannot be suspended.");
        if (IsDefault) throw new DomainException("The default white label cannot be suspended while it is the fallback tenant.");
        if (Host is null) throw new DomainException("A white label cannot be suspended without a host.");
        Status = WhiteLabelStatus.Suspended;
        UpdatedAt = now;
    }

    /// <summary>
    /// Marks this tenant as the fallback for unmatched hosts. Only an active tenant can serve that role, and
    /// uniqueness is enforced by a filtered unique index rather than by a read-then-write. Because that index is
    /// checked per row, a handover must clear the previous default and flush it before claiming the role here,
    /// inside the same transaction.
    /// </summary>
    /// <summary>
    /// Hides the brand from the site. Repeating it keeps the original moment; the fallback tenant cannot be hidden
    /// while it holds that role, for the same reason it cannot be suspended.
    /// </summary>
    public void Disable(DateTimeOffset now)
    {
        if (IsDisabled) return;
        if (IsPlatform) throw new DomainException("The platform white label cannot be switched off.");
        if (IsDefault) throw new DomainException("The default white label cannot be disabled while it is the fallback tenant.");
        DisabledAt = now;
        UpdatedAt = now;
    }

    public void Enable(DateTimeOffset now)
    {
        if (!IsDisabled) return;
        DisabledAt = null;
        UpdatedAt = now;
    }

    public void MarkDefault(DateTimeOffset now)
    {
        if (Status != WhiteLabelStatus.Active) throw new DomainException("Only an active white label can be the default tenant.");
        if (IsDisabled) throw new DomainException("A disabled white label cannot be the default tenant.");
        IsDefault = true;
        UpdatedAt = now;
    }

    public void ClearDefault(DateTimeOffset now)
    {
        IsDefault = false;
        UpdatedAt = now;
    }

    /// <summary>
    /// Creates or replaces the palette of one theme mode. A tenant holds at most one scheme per mode, so an existing
    /// row is updated in place instead of accumulating history.
    /// </summary>
    /// <returns>
    /// The stored scheme and whether it was created rather than replaced. A persistence caller must add a created
    /// scheme to its own set: the aggregate assigns the identifier up front, so a tracker that discovers the child
    /// only through this navigation reads the populated key as an existing row and would issue an update for a row
    /// that does not exist yet.
    /// </returns>
    public (ColorScheme Scheme, bool Created) SetColorScheme(ColorSchemeMode mode, string name, ColorPalette palette,
        string? extraTokensJson, DateTimeOffset now)
    {
        if (!Enum.IsDefined(mode)) throw new DomainException("Colour scheme mode must be Light or Dark.");
        var existing = ColorSchemes.SingleOrDefault(scheme => scheme.Mode == mode);
        if (existing is not null)
        {
            existing.Update(name, palette, extraTokensJson, now);
            UpdatedAt = now;
            return (existing, false);
        }

        var created = ColorScheme.Create(Id, mode, name, palette, extraTokensJson, now);
        ColorSchemes.Add(created);
        UpdatedAt = now;
        return (created, true);
    }

    public static string NormalizeSlug(string value)
    {
        var slug = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (slug.Length is < 2 or > MaximumSlugLength)
            throw new DomainException($"White label slug must contain 2 to {MaximumSlugLength} characters.");
        var edgesAreAlphanumeric = IsSlugAlphanumeric(slug[0]) && IsSlugAlphanumeric(slug[^1]);
        if (!edgesAreAlphanumeric || slug.Any(character => !IsSlugAlphanumeric(character) && character != '-'))
            throw new DomainException("White label slug must contain latin letters, digits or hyphens and start and end with a letter or digit.");
        return slug;
    }

    /// <summary>
    /// Accepts a bare DNS name only. A scheme, port, path or credential belongs to configuration, not to the tenant
    /// binding, and would silently never match the request host header.
    /// </summary>
    public static string? NormalizeHost(string? value)
    {
        var host = value?.Trim().Trim('.').ToLowerInvariant() ?? string.Empty;
        if (host.Length == 0) return null;
        if (host.Length > MaximumHostLength)
            throw new DomainException($"White label host must not exceed {MaximumHostLength} characters.");
        var labels = host.Split('.');
        if (labels.Length < 2 || labels.Any(label => label.Length is 0 or > 63
                || !IsSlugAlphanumeric(label[0]) || !IsSlugAlphanumeric(label[^1])
                || label.Any(character => !IsSlugAlphanumeric(character) && character != '-')))
            throw new DomainException("White label host must be a bare domain name such as brand.example.com.");
        return host;
    }

    public static string NormalizeLocale(string value)
    {
        var locale = value?.Trim().ToLowerInvariant() ?? string.Empty;
        return locale is "ru" or "en" ? locale : throw new DomainException("White label locale must be ru or en.");
    }

    private static bool IsSlugAlphanumeric(char character) => character is >= 'a' and <= 'z' or >= '0' and <= '9';

    private static string RequireText(string value, string name, int maxLength)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.Length is 0 || trimmed.Length > maxLength)
            throw new DomainException($"{name} is required and must not exceed {maxLength} characters.");
        return trimmed;
    }

    private static string? NormalizeUrl(string? value)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.Length == 0) return null;
        if (!AssetUrl.IsAllowed(trimmed)) throw new DomainException("invalid_asset_url");
        if (trimmed.Length > MaximumUrlLength) throw new DomainException("White label asset URL is too long.");
        return trimmed;
    }

    private static string? NormalizeEmail(string? value)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.Length == 0) return null;
        if (trimmed.Length > MaximumEmailLength || !trimmed.Contains('@', StringComparison.Ordinal))
            throw new DomainException("White label support email is invalid.");
        return trimmed;
    }
}

/// <summary>
/// The semantic palette of one theme mode. Every token is a normalised <c>#rrggbb</c> string, so the same value can
/// be written straight into a CSS custom property without a second conversion at the edge.
/// </summary>
/// <remarks>
/// The tokens map one to one onto the public site variables: <c>Background</c> to <c>--bg</c>,
/// <c>BackgroundSoft</c> to <c>--bg-soft</c>, <c>Surface</c> to <c>--panel</c>, <c>SurfaceRaised</c> to
/// <c>--panel-raised</c>, <c>Border</c> to <c>--line</c>, <c>TextPrimary</c> to <c>--text</c>,
/// <c>TextMuted</c> to <c>--muted</c>, <c>Accent</c> to <c>--lime</c>, <c>AccentHover</c> to <c>--lime-hover</c>,
/// <c>AccentContrast</c> to <c>--on-accent</c>, <c>Positive</c> to <c>--success-copy</c>, <c>Negative</c> to
/// <c>--red</c>, <c>Warning</c> to <c>--orange</c> and <c>Info</c> to <c>--cyan</c>.
/// </remarks>
public sealed record ColorPalette(
    string Background,
    string BackgroundSoft,
    string Surface,
    string SurfaceRaised,
    string Border,
    string TextPrimary,
    string TextMuted,
    string Accent,
    string AccentHover,
    string AccentContrast,
    string Positive,
    string Negative,
    string Warning,
    string Info)
{
    /// <summary>Column and CSS token order used by the schema, the check constraint and the tests.</summary>
    public static readonly string[] TokenNames =
    [
        nameof(Background), nameof(BackgroundSoft), nameof(Surface), nameof(SurfaceRaised), nameof(Border),
        nameof(TextPrimary), nameof(TextMuted), nameof(Accent), nameof(AccentHover), nameof(AccentContrast),
        nameof(Positive), nameof(Negative), nameof(Warning), nameof(Info)
    ];

    /// <summary>Returns the same palette with every token validated and lowercased to <c>#rrggbb</c>.</summary>
    public ColorPalette Normalize() => new(
        NormalizeColor(Background, nameof(Background)),
        NormalizeColor(BackgroundSoft, nameof(BackgroundSoft)),
        NormalizeColor(Surface, nameof(Surface)),
        NormalizeColor(SurfaceRaised, nameof(SurfaceRaised)),
        NormalizeColor(Border, nameof(Border)),
        NormalizeColor(TextPrimary, nameof(TextPrimary)),
        NormalizeColor(TextMuted, nameof(TextMuted)),
        NormalizeColor(Accent, nameof(Accent)),
        NormalizeColor(AccentHover, nameof(AccentHover)),
        NormalizeColor(AccentContrast, nameof(AccentContrast)),
        NormalizeColor(Positive, nameof(Positive)),
        NormalizeColor(Negative, nameof(Negative)),
        NormalizeColor(Warning, nameof(Warning)),
        NormalizeColor(Info, nameof(Info)));

    /// <summary>
    /// Accepts <c>#rgb</c> and <c>#rrggbb</c> in any case and returns lowercase <c>#rrggbb</c>. Shorthand is
    /// expanded here rather than at a rendering boundary so one stored row always yields one exact colour.
    /// </summary>
    public static string NormalizeColor(string value, string token)
    {
        var color = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (color.Length is not (4 or 7) || color[0] != '#' || !color[1..].All(IsHexDigit))
            throw new DomainException($"Colour token {token} must be a hex value such as #1a2b3c.");
        return color.Length == 7
            ? color
            : $"#{color[1]}{color[1]}{color[2]}{color[2]}{color[3]}{color[3]}";
    }

    private static bool IsHexDigit(char character) => character is >= '0' and <= '9' or >= 'a' and <= 'f';
}

/// <summary>
/// The palette one white label serves for one theme mode. A tenant holds at most one scheme per mode; the named
/// tokens carry the values every surface needs, and <c>ExtraTokensJson</c> carries the long tail of derived
/// variables an operator may override without a schema change.
/// </summary>
public sealed class ColorScheme
{
    public const int MaximumNameLength = 120;
    public const int MaximumColorLength = 7;
    public const int MaximumExtraTokensLength = 8_000;

    private ColorScheme() { }

    private ColorScheme(Guid whiteLabelId, ColorSchemeMode mode, string name, ColorPalette palette,
        string? extraTokensJson, DateTimeOffset now)
    {
        Id = Guid.NewGuid();
        WhiteLabelId = whiteLabelId;
        Mode = mode;
        CreatedAt = now;
        Apply(name, palette, extraTokensJson, now);
    }

    public Guid Id { get; private set; }
    public Guid WhiteLabelId { get; private set; }
    public ColorSchemeMode Mode { get; private set; }
    public string Name { get; private set; } = string.Empty;

    public string Background { get; private set; } = string.Empty;
    public string BackgroundSoft { get; private set; } = string.Empty;
    public string Surface { get; private set; } = string.Empty;
    public string SurfaceRaised { get; private set; } = string.Empty;
    public string Border { get; private set; } = string.Empty;
    public string TextPrimary { get; private set; } = string.Empty;
    public string TextMuted { get; private set; } = string.Empty;
    public string Accent { get; private set; } = string.Empty;
    public string AccentHover { get; private set; } = string.Empty;
    public string AccentContrast { get; private set; } = string.Empty;
    public string Positive { get; private set; } = string.Empty;
    public string Negative { get; private set; } = string.Empty;
    public string Warning { get; private set; } = string.Empty;
    public string Info { get; private set; } = string.Empty;

    /// <summary>Optional JSON object of additional CSS token overrides. <c>null</c> means "no overrides".</summary>
    public string? ExtraTokensJson { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    internal static ColorScheme Create(Guid whiteLabelId, ColorSchemeMode mode, string name, ColorPalette palette,
        string? extraTokensJson, DateTimeOffset now) =>
        new(whiteLabelId, mode, name, palette, extraTokensJson, now);

    internal void Update(string name, ColorPalette palette, string? extraTokensJson, DateTimeOffset now) =>
        Apply(name, palette, extraTokensJson, now);

    public ColorPalette ToPalette() => new(
        Background, BackgroundSoft, Surface, SurfaceRaised, Border, TextPrimary, TextMuted,
        Accent, AccentHover, AccentContrast, Positive, Negative, Warning, Info);

    private void Apply(string name, ColorPalette palette, string? extraTokensJson, DateTimeOffset now)
    {
        var trimmedName = name?.Trim() ?? string.Empty;
        if (trimmedName.Length is 0 || trimmedName.Length > MaximumNameLength)
            throw new DomainException($"Colour scheme name is required and must not exceed {MaximumNameLength} characters.");
        ArgumentNullException.ThrowIfNull(palette);

        // Both the palette and the overrides are validated before the first assignment, so a rejected update leaves
        // the previously served scheme intact instead of half-replaced.
        var normalized = palette.Normalize();
        var extraTokens = NormalizeExtraTokens(extraTokensJson);
        Name = trimmedName;
        Background = normalized.Background;
        BackgroundSoft = normalized.BackgroundSoft;
        Surface = normalized.Surface;
        SurfaceRaised = normalized.SurfaceRaised;
        Border = normalized.Border;
        TextPrimary = normalized.TextPrimary;
        TextMuted = normalized.TextMuted;
        Accent = normalized.Accent;
        AccentHover = normalized.AccentHover;
        AccentContrast = normalized.AccentContrast;
        Positive = normalized.Positive;
        Negative = normalized.Negative;
        Warning = normalized.Warning;
        Info = normalized.Info;
        ExtraTokensJson = extraTokens;
        UpdatedAt = now;
    }

    private static string? NormalizeExtraTokens(string? value)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.Length == 0) return null;
        if (trimmed.Length > MaximumExtraTokensLength)
            throw new DomainException($"Colour scheme overrides must not exceed {MaximumExtraTokensLength} characters.");
        if (trimmed[0] != '{' || trimmed[^1] != '}')
            throw new DomainException("Colour scheme overrides must be a JSON object.");
        return trimmed;
    }
}
