using System.Data;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using PredictionMarket.Domain.Branding;
using PredictionMarket.Domain.Common;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api;

/// <summary>
/// White-label tenant surface. Reads are public because the very first server render of a branded page needs them
/// before any session exists; writes are admin-only, because creating a tenant claims a host and a slug.
/// <para>
/// The colour-scheme read deliberately returns <c>text/css</c> rather than JSON: the browser applies it as a
/// stylesheet, so no client code has to map tokens onto custom properties, and a stale palette cannot leak into a
/// hydration mismatch. The behaviour contract is <c>docs/white-label-contract.md</c>.
/// </para>
/// </summary>
public static partial class WhiteLabelEndpoints
{
    /// <summary>The tenant catalog is bounded, not paginated. The response reports the true total so a caller can see it was cut.</summary>
    internal const int MaximumListSize = 200;

    internal const int MaximumExtraTokens = 64;

    /// <summary>
    /// How many unpublished brands one participant may keep. A bound, not a business rule: the constructor writes
    /// rows from a public-facing page, so it must not be an unbounded growth path.
    /// </summary>
    internal const int MaximumDraftsPerUser = 20;

    /// <summary>Mirrors <c>defaultTheme</c> in <c>apps/web/lib/theme.ts</c>, so an omitted mode matches the site default.</summary>
    internal const ColorSchemeMode DefaultMode = ColorSchemeMode.Dark;

    public static IEndpointRouteBuilder MapWhiteLabelEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var tenants = endpoints.MapGroup("/api/whitelabels").WithTags("White label");
        // The literal segment wins over {slug} by routing precedence, so the preview route cannot be shadowed.
        tenants.MapGet("/preview/{id:guid}", GetWhiteLabelPreviewAsync);
        tenants.MapGet("/{slug}", GetWhiteLabelAsync);
        tenants.MapGet("/{slug}/theme.css", GetColorSchemeCssAsync);

        // A participant may build and preview a brand, never publish one: these create and edit a Draft with no host.
        var constructor = endpoints.MapGroup("/api/whitelabels").WithTags("White label")
            .RequireAuthorization(AuthPolicies.User)
            .RequireRateLimiting(AuthPolicies.WhiteLabelRateLimit);
        constructor.MapPost("/drafts", CreateDraftAsync).RequireAntiforgery();
        constructor.MapPut("/drafts/{id:guid}", UpdateDraftAsync).RequireAntiforgery();

        // ADR 0004: platform administrators manage every brand; a white-label administrator reads and brands only its
        // own white label. Publication status and the site switch decide whether a white label exists for its clients
        // and administrators, so only the super admin changes them.
        var admin = endpoints.MapGroup("/api/admin").WithTags("Admin white label").RequireAuthorization(AuthPolicies.Admin);
        admin.MapGet("/whitelabels", async (ClaimsPrincipal principal, PredictionMarketDbContext db, CancellationToken ct) =>
        {
            var scope = AdminScope.From(principal);
            if (scope.IsPlatform) return Results.Ok(await LoadWhiteLabelsAsync(db, ct));
            var rows = await LoadAdminRowsAsync(db.WhiteLabels.AsNoTracking().Where(x => x.Id == scope.WhiteLabelId), db, ct);
            return Results.Ok(new AdminWhiteLabelListResponse(rows.Count, MaximumListSize, rows));
        }).AddEndpointFilter(RequireBrandRead);
        admin.MapGet("/whitelabels/{id:guid}", GetAdminWhiteLabelAsync).AddEndpointFilter(RequireBrandRead).AddEndpointFilter(OwnWhiteLabelOnly);
        admin.MapPost("/whitelabels", (WhiteLabelRequest request, PredictionMarketDbContext db, TimeProvider clock, ClaimsPrincipal principal, CancellationToken ct) =>
            CreateWhiteLabelAsync(request, db, clock, ct, principal.GetUserId()))
            .RequirePermission(PredictionMarket.Domain.Administration.AdminPermissions.PlatformWhiteLabels).RequireAntiforgery();
        admin.MapPut("/whitelabels/{id:guid}", (Guid id, WhiteLabelUpdateRequest request, ClaimsPrincipal principal,
            PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct) =>
            UpdateWhiteLabelAsync(id, request, db, clock, ct, AdminScope.From(principal).IsSuperAdmin, principal.GetUserId()))
            .RequirePermission(PredictionMarket.Domain.Administration.AdminPermissions.WhiteLabelSettingsManage)
            .RequireAntiforgery().AddEndpointFilter(OwnWhiteLabelOnly).AddEndpointFilter(PublicationSuperAdminOnly);
        admin.MapPost("/whitelabels/{id:guid}/colorschemes", SaveColorSchemeAsync)
            .RequirePermission(PredictionMarket.Domain.Administration.AdminPermissions.WhiteLabelSettingsManage)
            .RequireAntiforgery().AddEndpointFilter(OwnWhiteLabelOnly);
        admin.MapPost("/whitelabels/{id:guid}/disable", (Guid id, PredictionMarketDbContext db, TimeProvider clock, ClaimsPrincipal principal, CancellationToken ct) => SetVisibilityAsync(id, true, db, clock, ct, principal.GetUserId())).RequireAuthorization(AuthPolicies.SuperAdmin)
            .RequireAntiforgery().AddEndpointFilter(CancelOrdersAfterDeactivation);
        admin.MapPost("/whitelabels/{id:guid}/enable", (Guid id, PredictionMarketDbContext db, TimeProvider clock, ClaimsPrincipal principal, CancellationToken ct) => SetVisibilityAsync(id, false, db, clock, ct, principal.GetUserId())).RequireAuthorization(AuthPolicies.SuperAdmin).RequireAntiforgery();
        WhiteLabelCatalogAccessEndpoints.Map(admin);
        return endpoints;
    }

    // ---------------------------------------------------------------- public reads

    /// <summary>
    /// One served tenant by slug. Only an <c>Active</c> tenant is public: a draft has no host yet and a suspended
    /// brand must stop rendering, and neither should be reachable just because its slug was guessed.
    /// </summary>
    internal static async Task<IResult> GetWhiteLabelAsync(string slug, PredictionMarketDbContext db, CancellationToken ct)
    {
        var normalizedSlug = NormalizeLookupSlug(slug);
        if (normalizedSlug is null) return Results.NotFound();

        var whiteLabel = await db.WhiteLabels.AsNoTracking()
            .Where(x => x.Slug == normalizedSlug && x.Status == WhiteLabelStatus.Active && x.DisabledAt == null)
            .Select(x => new
            {
                x.Id, x.Slug, x.Name, x.Host, x.Status, x.IsDefault, x.DefaultLocale,
                x.LogoUrl, x.LogoDarkUrl, x.FaviconUrl, x.SupportEmail, x.CreatedAt, x.UpdatedAt,
                Schemes = x.ColorSchemes.Select(scheme => new { scheme.Mode, scheme.Name, scheme.UpdatedAt }).ToList()
            })
            .SingleOrDefaultAsync(ct);
        if (whiteLabel is null) return Results.NotFound();

        return Results.Ok(new WhiteLabelResponse(
            whiteLabel.Id, whiteLabel.Slug, whiteLabel.Name, whiteLabel.Host, whiteLabel.Status, whiteLabel.IsDefault,
            whiteLabel.DefaultLocale, whiteLabel.LogoUrl, whiteLabel.LogoDarkUrl, whiteLabel.FaviconUrl,
            whiteLabel.SupportEmail,
            [.. whiteLabel.Schemes.OrderBy(scheme => scheme.Mode)
                .Select(scheme => new ColorSchemeLink(scheme.Mode, scheme.Name, CssUrl(whiteLabel.Slug, scheme.Mode), scheme.UpdatedAt))],
            whiteLabel.CreatedAt, whiteLabel.UpdatedAt));
    }

    /// <summary>
    /// The palette of one mode as a stylesheet. Served with an <c>ETag</c> derived from the row's own
    /// <c>UpdatedAt</c>, so a page load after an operator edit refetches and every load before it does not.
    /// </summary>
    internal static async Task<IResult> GetColorSchemeCssAsync(string slug, string? mode, HttpContext http,
        PredictionMarketDbContext db, CancellationToken ct)
    {
        var normalizedSlug = NormalizeLookupSlug(slug);
        if (normalizedSlug is null) return Results.NotFound();
        if (!TryParseMode(mode, out var parsedMode))
            return Results.BadRequest(new { error = "unknown_colorscheme_mode" });

        var scheme = await db.ColorSchemes.AsNoTracking()
            .Where(x => x.Mode == parsedMode && db.WhiteLabels.Any(tenant =>
                tenant.Id == x.WhiteLabelId && tenant.Slug == normalizedSlug && tenant.Status == WhiteLabelStatus.Active
                && tenant.DisabledAt == null))
            .SingleOrDefaultAsync(ct);
        if (scheme is null) return Results.NotFound();

        var etag = $"W/\"{scheme.UpdatedAt.UtcTicks:x}\"";
        http.Response.Headers.ETag = etag;
        http.Response.Headers.CacheControl = "public, max-age=60";
        var conditional = http.Request.Headers.IfNoneMatch;
        if (conditional.Count > 0 && conditional.Any(value => value == etag || value == "*"))
            return Results.StatusCode(StatusCodes.Status304NotModified);

        return Results.Text(BuildCss(normalizedSlug, scheme), "text/css; charset=utf-8");
    }

    /// <summary>
    /// One brand by identifier, in any status, with its full palettes. This is the preview link the constructor
    /// hands back, so it must serve a <c>Draft</c> too: the unguessable identifier is the capability, which is why
    /// the response carries no owner, host or fallback flag. A brand an operator switched off the site is <c>404</c>
    /// here like an unknown one, so the link cannot reveal that it exists.
    /// </summary>
    internal static async Task<IResult> GetWhiteLabelPreviewAsync(Guid id, PredictionMarketDbContext db, CancellationToken ct)
    {
        var whiteLabel = await db.WhiteLabels.AsNoTracking()
            .Include(x => x.ColorSchemes)
            .SingleOrDefaultAsync(x => x.Id == id && x.DisabledAt == null && x.Status != WhiteLabelStatus.Suspended, ct);
        // A suspended white label does not exist for visitors either (ADR 0004): its brand pages are not served.
        if (whiteLabel is null) return Results.NotFound();

        return Results.Ok(new WhiteLabelPreviewResponse(
            whiteLabel.Id, whiteLabel.Slug, whiteLabel.Name, whiteLabel.Status, whiteLabel.DefaultLocale,
            whiteLabel.LogoUrl, whiteLabel.LogoDarkUrl, whiteLabel.FaviconUrl, whiteLabel.SupportEmail,
            [.. whiteLabel.ColorSchemes.OrderBy(scheme => scheme.Mode).Select(ToPreviewScheme)],
            whiteLabel.CreatedAt, whiteLabel.UpdatedAt));
    }

    // ---------------------------------------------------------------- self-service constructor

    private static ValueTask<object?> RequireBrandRead(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var scope = AdminScope.From(context.HttpContext.User);
        return scope.Has(PredictionMarket.Domain.Administration.AdminPermissions.PlatformWhiteLabels) ||
            scope.Has(PredictionMarket.Domain.Administration.AdminPermissions.WhiteLabelSettingsManage) ||
            scope.Has(PredictionMarket.Domain.Administration.AdminPermissions.MarketVisibilityManage)
            ? next(context) : ValueTask.FromResult<object?>(Results.Forbid());
    }

    internal static async Task<IResult> CreateDraftAsync(WhiteLabelDraftRequest request, ClaimsPrincipal principal,
        PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var ownerUserId = principal.GetUserId();
        foreach (var url in new[] { request.LogoUrl, request.LogoDarkUrl, request.FaviconUrl }.Where(x => !string.IsNullOrEmpty(x)))
            if (!url!.StartsWith("/api/media/white-labels/", StringComparison.Ordinal) ||
                !PredictionMarket.Application.Media.MediaObjectNameValidator.TryValidate(url["/api/media/".Length..], out _))
                return Results.BadRequest(new { error = "invalid_asset_url" });
        var rejection = ValidateSchemes(request.ColorSchemes);
        if (rejection is not null) return rejection;

        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct) : null;
        var loginId = await db.Users.AsNoTracking().Where(u => u.Id == ownerUserId).Select(u => (Guid?)u.AccountId).SingleOrDefaultAsync(ct);
        if (db.Database.IsNpgsql())
        {
            if (loginId is null) return Results.Unauthorized();
            await db.Accounts.FromSqlInterpolated($"""SELECT * FROM accounts WHERE "Id" = {loginId.Value} FOR UPDATE""").AsNoTracking().SingleAsync(ct);
        }
        var kept = await db.WhiteLabels.CountAsync(x => x.Status == WhiteLabelStatus.Draft &&
            (x.OwnerUserId == ownerUserId || db.Users.Any(u => u.Id == x.OwnerUserId && u.AccountId == loginId)), ct);
        if (kept >= MaximumDraftsPerUser)
            return Results.Conflict(new { error = "whitelabel_draft_limit_reached", limit = MaximumDraftsPerUser });

        var slug = await ResolveDraftSlugAsync(request.Slug, request.Name, db, ct);
        if (slug is null) return Results.Conflict(new { error = "whitelabel_slug_taken" });

        var now = clock.GetUtcNow();
        var whiteLabel = WhiteLabel.CreateDraft(slug, request.Name, request.DefaultLocale ?? "ru", ownerUserId, now);
        whiteLabel.SetBranding(request.LogoUrl, request.LogoDarkUrl, request.FaviconUrl, request.SupportEmail, now);
        db.WhiteLabels.Add(whiteLabel);
        ApplySchemes(db, whiteLabel, request.ColorSchemes, now);

        var conflict = await TrySaveAsync(db, ct);
        if (conflict is null && transaction is not null) await transaction.CommitAsync(ct);
        return conflict ?? Results.Created($"/api/whitelabels/preview/{whiteLabel.Id}", DraftResponse(whiteLabel));
    }

    /// <summary>
    /// Replaces an own draft. A draft the caller does not own, or one an operator has already published, is reported
    /// as absent rather than forbidden: the identifier is the only capability, and a distinct answer would confirm
    /// that somebody else's brand lives at this address.
    /// </summary>
    internal static async Task<IResult> UpdateDraftAsync(Guid id, WhiteLabelDraftRequest request, ClaimsPrincipal principal,
        PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var ownerUserId = principal.GetUserId();
        foreach (var url in new[] { request.LogoUrl, request.LogoDarkUrl, request.FaviconUrl }.Where(x => !string.IsNullOrEmpty(x)))
            if (!url!.StartsWith("/api/media/white-labels/", StringComparison.Ordinal) ||
                !PredictionMarket.Application.Media.MediaObjectNameValidator.TryValidate(url["/api/media/".Length..], out _))
                return Results.BadRequest(new { error = "invalid_asset_url" });
        var rejection = ValidateSchemes(request.ColorSchemes);
        if (rejection is not null) return rejection;

        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct) : null;
        await LockWhiteLabelAsync(db, id, ct);
        var whiteLabel = await db.WhiteLabels.Include(x => x.ColorSchemes).SingleOrDefaultAsync(x => x.Id == id, ct);
        if (whiteLabel is null || !whiteLabel.IsEditableBy(ownerUserId)) return Results.NotFound();

        var now = clock.GetUtcNow();
        whiteLabel.Rename(request.Name, now);
        whiteLabel.SetDefaultLocale(request.DefaultLocale ?? whiteLabel.DefaultLocale, now);
        whiteLabel.SetBranding(request.LogoUrl, request.LogoDarkUrl, request.FaviconUrl, request.SupportEmail, now);
        ApplySchemes(db, whiteLabel, request.ColorSchemes, now);

        var conflict = await TrySaveAsync(db, ct);
        if (conflict is null && transaction is not null) await transaction.CommitAsync(ct);
        return conflict ?? Results.Ok(DraftResponse(whiteLabel));
    }

    private static void ApplySchemes(PredictionMarketDbContext db, WhiteLabel whiteLabel,
        IReadOnlyList<ColorSchemeRequest> schemes, DateTimeOffset now)
    {
        foreach (var scheme in schemes)
        {
            var (saved, created) = whiteLabel.SetColorScheme(scheme.Mode, scheme.Name, scheme.Palette!.ToPalette(),
                WriteExtraTokens(scheme.ExtraTokens), now);
            // The aggregate assigns the identifier, so a scheme reached only through the tenant's navigation is read
            // as an existing row. Adding it explicitly is what makes a new palette an insert.
            if (created) db.ColorSchemes.Add(saved);
        }
    }

    /// <summary>
    /// Validates every requested palette before the first one is applied, so a rejected second mode cannot leave the
    /// first one written. It repeats the guards <c>SaveColorSchemeAsync</c> applies to a single palette.
    /// </summary>
    internal static IResult? ValidateSchemes(IReadOnlyList<ColorSchemeRequest>? schemes)
    {
        if (schemes is null || schemes.Count == 0)
            return Results.BadRequest(new { error = "colorscheme_palette_required" });
        if (schemes.Any(scheme => !Enum.IsDefined(scheme.Mode)))
            return Results.BadRequest(new { error = "unknown_colorscheme_mode" });
        if (schemes.Select(scheme => scheme.Mode).Distinct().Count() != schemes.Count)
            return Results.BadRequest(new { error = "colorscheme_duplicate_mode" });

        foreach (var scheme in schemes)
        {
            if (scheme.Palette is null) return Results.BadRequest(new { error = "colorscheme_palette_required" });
            if (scheme.ExtraTokens is { Count: > MaximumExtraTokens })
                return Results.BadRequest(new { error = "colorscheme_too_many_tokens", limit = MaximumExtraTokens });
            var invalidToken = FirstInvalidExtraToken(scheme.ExtraTokens);
            if (invalidToken is not null)
                return Results.BadRequest(new { error = "colorscheme_token_invalid", token = invalidToken });
        }

        return null;
    }

    /// <summary>
    /// An explicit slug is taken at face value and conflicts if it is in use; a derived one is disambiguated with a
    /// short suffix, because a brand name the participant did not choose as a key should not block the save.
    /// </summary>
    internal static async Task<string?> ResolveDraftSlugAsync(string? requestedSlug, string name,
        PredictionMarketDbContext db, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(requestedSlug))
        {
            var explicitSlug = WhiteLabel.NormalizeSlug(requestedSlug);
            return await db.WhiteLabels.AnyAsync(x => x.Slug == explicitSlug, ct) ? null : explicitSlug;
        }

        var seed = SlugFromName(name);
        if (!await db.WhiteLabels.AnyAsync(x => x.Slug == seed, ct)) return seed;

        var stem = (seed.Length > WhiteLabel.MaximumSlugLength - 5 ? seed[..(WhiteLabel.MaximumSlugLength - 5)] : seed)
            .TrimEnd('-');
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var candidate = $"{stem}-{Guid.NewGuid():N}"[..(stem.Length + 5)];
            if (!await db.WhiteLabels.AnyAsync(x => x.Slug == candidate, ct)) return candidate;
        }

        return null;
    }

    /// <summary>
    /// Derives a slug from a brand name. Cyrillic is transliterated rather than stripped: the platform's own copy is
    /// Russian, so a Russian brand name must not collapse to an empty key.
    /// </summary>
    internal static string SlugFromName(string name)
    {
        var slug = new StringBuilder();
        foreach (var character in (name ?? string.Empty).Trim().ToLowerInvariant())
        {
            if (char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character)) slug.Append(character);
            else if (Transliteration.TryGetValue(character, out var latin)) slug.Append(latin);
            else if (slug.Length > 0 && slug[^1] != '-') slug.Append('-');
        }

        var trimmed = slug.ToString().Trim('-');
        if (trimmed.Length > WhiteLabel.MaximumSlugLength) trimmed = trimmed[..WhiteLabel.MaximumSlugLength].Trim('-');
        return trimmed.Length >= 2 ? trimmed : "brand";
    }

    private static readonly Dictionary<char, string> Transliteration = new()
    {
        ['а'] = "a", ['б'] = "b", ['в'] = "v", ['г'] = "g", ['д'] = "d", ['е'] = "e", ['ё'] = "e", ['ж'] = "zh",
        ['з'] = "z", ['и'] = "i", ['й'] = "i", ['к'] = "k", ['л'] = "l", ['м'] = "m", ['н'] = "n", ['о'] = "o",
        ['п'] = "p", ['р'] = "r", ['с'] = "s", ['т'] = "t", ['у'] = "u", ['ф'] = "f", ['х'] = "h", ['ц'] = "ts",
        ['ч'] = "ch", ['ш'] = "sh", ['щ'] = "sch", ['ъ'] = "", ['ы'] = "y", ['ь'] = "", ['э'] = "e", ['ю'] = "yu",
        ['я'] = "ya"
    };

    private static WhiteLabelDraftResponse DraftResponse(WhiteLabel whiteLabel) => new(
        whiteLabel.Id, whiteLabel.Slug, whiteLabel.Name, whiteLabel.Status,
        $"/white-labels/{whiteLabel.Id}",
        [.. whiteLabel.ColorSchemes.OrderBy(scheme => scheme.Mode).Select(ToPreviewScheme)],
        whiteLabel.UpdatedAt);

    private static WhiteLabelPreviewSchemeResponse ToPreviewScheme(ColorScheme scheme) => new(
        scheme.Mode, scheme.Name, ColorPalettePayload.From(scheme.ToPalette()),
        ReadExtraTokens(scheme.ExtraTokensJson), scheme.UpdatedAt);

    // ---------------------------------------------------------------- admin reads

    /// <summary>
    /// One tenant in any status, in the same shape as a catalog row, so the settings page edits exactly what the
    /// catalog lists and the two never drift apart.
    /// </summary>
    internal static async Task<IResult> GetAdminWhiteLabelAsync(Guid id, PredictionMarketDbContext db, CancellationToken ct)
    {
        var rows = await LoadAdminRowsAsync(db.WhiteLabels.AsNoTracking().Where(x => x.Id == id), db, ct);
        return rows.Count == 0 ? Results.NotFound() : Results.Ok(rows[0]);
    }

    internal static async Task<AdminWhiteLabelListResponse> LoadWhiteLabelsAsync(PredictionMarketDbContext db, CancellationToken ct)
    {
        var total = await db.WhiteLabels.AsNoTracking().CountAsync(ct);
        var rows = await LoadAdminRowsAsync(
            db.WhiteLabels.AsNoTracking().OrderBy(x => x.Slug).Take(MaximumListSize), db, ct);
        return new AdminWhiteLabelListResponse(total, MaximumListSize, rows);
    }

    internal static async Task<List<AdminWhiteLabelResponse>> LoadAdminRowsAsync(IQueryable<WhiteLabel> source,
        PredictionMarketDbContext db, CancellationToken ct)
    {
        var rows = await source
            .Select(x => new
            {
                x.Id, x.Slug, x.Name, x.Host, x.Status, x.IsDefault, x.DefaultLocale,
                x.LogoUrl, x.LogoDarkUrl, x.FaviconUrl, x.SupportEmail, x.DisabledAt, x.CreatedAt, x.UpdatedAt, x.OwnerUserId,
                // Null for an operator-created tenant, and also for a self-service draft whose profile is missing.
                OwnerHandle = db.UserProfiles.Where(profile => profile.UserId == x.OwnerUserId)
                    .Select(profile => profile.Handle).FirstOrDefault(),
                OwnerDisplayName = db.UserProfiles.Where(profile => profile.UserId == x.OwnerUserId)
                    .Select(profile => profile.DisplayName).FirstOrDefault(),
                Schemes = x.ColorSchemes.ToList()
            })
            .ToListAsync(ct);

        return [.. rows.Select(row => new AdminWhiteLabelResponse(
            row.Id, row.Slug, row.Name, row.Host, row.Status, row.IsDefault, row.DefaultLocale,
            row.LogoUrl, row.LogoDarkUrl, row.FaviconUrl, row.SupportEmail,
            row.DisabledAt, row.OwnerUserId, row.OwnerHandle, row.OwnerDisplayName, $"/white-labels/{row.Id}",
            [.. row.Schemes.OrderBy(scheme => scheme.Mode).Select(scheme => new AdminColorSchemeResponse(
                scheme.Id, scheme.Mode, scheme.Name, ColorPalettePayload.From(scheme.ToPalette()),
                ReadExtraTokens(scheme.ExtraTokensJson), CssUrl(row.Slug, scheme.Mode), scheme.CreatedAt, scheme.UpdatedAt))],
            row.CreatedAt, row.UpdatedAt))];
    }

    // ---------------------------------------------------------------- admin writes

    /// <summary>
    /// Creates a tenant. It always starts <c>Draft</c>: activation is a separate, explicit decision, because an
    /// active tenant begins serving a host to real visitors.
    /// </summary>
    internal static async Task<IResult> CreateWhiteLabelAsync(WhiteLabelRequest request, PredictionMarketDbContext db,
        TimeProvider clock, CancellationToken ct, Guid? actorId = null)
    {
        var slug = WhiteLabel.NormalizeSlug(request.Slug);
        var host = WhiteLabel.NormalizeHost(request.Host);
        if (await db.WhiteLabels.AnyAsync(x => x.Slug == slug, ct))
            return Results.Conflict(new { error = "whitelabel_slug_taken" });
        if (host is not null && await db.WhiteLabels.AnyAsync(x => x.Host == host, ct))
            return Results.Conflict(new { error = "whitelabel_host_taken" });

        var now = clock.GetUtcNow();
        var whiteLabel = WhiteLabel.Create(slug, request.Name, host, request.DefaultLocale ?? "ru", now);
        whiteLabel.SetBranding(request.LogoUrl, request.LogoDarkUrl, request.FaviconUrl, request.SupportEmail, now);
        db.WhiteLabels.Add(whiteLabel);

        if (actorId is { } actor) db.OutboxMessages.Add(AdminActionAudit.WhiteLabelAccess(actor, whiteLabel.Id, "create", "previous", whiteLabel.Status.ToString(), now));
        var conflict = await TrySaveAsync(db, ct);
        return conflict ?? Results.Created($"/api/whitelabels/{whiteLabel.Slug}",
            new WhiteLabelCreatedResponse(whiteLabel.Id, whiteLabel.Slug, whiteLabel.Status));
    }

    /// <summary>
    /// Replaces the mutable representation of one tenant, including its serving status. <c>Draft</c> is a one-way
    /// starting state: a tenant that has been served cannot be rewound into a state where a host is optional.
    /// </summary>
    internal static async Task<IResult> UpdateWhiteLabelAsync(Guid id, WhiteLabelUpdateRequest request,
        PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct, bool mayPublish, Guid? actorId = null)
    {
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct) : null;
        await LockWhiteLabelAsync(db, id, ct);
        var whiteLabel = await db.WhiteLabels.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (whiteLabel is null) return Results.NotFound();
        if (!mayPublish && (request.Status != whiteLabel.Status || WhiteLabel.NormalizeHost(request.Host) != whiteLabel.Host))
            return Results.Json(new { error = "whitelabel_publication_super_admin_only" }, statusCode: StatusCodes.Status403Forbidden);
        if (!Enum.IsDefined(request.Status))
            return Results.BadRequest(new { error = "unknown_whitelabel_status" });
        if (request.Status == WhiteLabelStatus.Draft && whiteLabel.Status != WhiteLabelStatus.Draft)
            return Results.Conflict(new { error = "whitelabel_cannot_return_to_draft" });

        var host = WhiteLabel.NormalizeHost(request.Host);
        if (host is not null && await db.WhiteLabels.AnyAsync(x => x.Host == host && x.Id != id, ct))
            return Results.Conflict(new { error = "whitelabel_host_taken" });

        var now = clock.GetUtcNow();
        whiteLabel.Rename(request.Name, now);
        whiteLabel.SetDefaultLocale(request.DefaultLocale ?? whiteLabel.DefaultLocale, now);
        whiteLabel.SetBranding(request.LogoUrl, request.LogoDarkUrl, request.FaviconUrl, request.SupportEmail, now);
        // The host is written before the status transition: activation requires one, and dropping it is refused
        // once the tenant has left Draft.
        whiteLabel.SetHost(host, now);
        if (request.Status == WhiteLabelStatus.Active) whiteLabel.Activate(now);
        else if (request.Status == WhiteLabelStatus.Suspended) whiteLabel.Suspend(now);

        if (actorId is { } actor) db.OutboxMessages.Add(AdminActionAudit.WhiteLabelAccess(actor, whiteLabel.Id, "update", "previous", whiteLabel.Status.ToString(), now));
        var conflict = await TrySaveAsync(db, ct);
        if (conflict is null && transaction is not null) await transaction.CommitAsync(ct);
        return conflict ?? Results.NoContent();
    }

    /// <summary>
    /// Saves the palette of one theme mode. This is an upsert by design: a tenant holds exactly one scheme per mode,
    /// so re-saving <c>Dark</c> replaces the served palette instead of adding a second one.
    /// </summary>
    internal static async Task<IResult> SaveColorSchemeAsync(Guid id, ColorSchemeRequest request,
        PredictionMarketDbContext db, TimeProvider clock, CancellationToken ct)
    {
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct) : null;
        await LockWhiteLabelAsync(db, id, ct);
        var whiteLabel = await db.WhiteLabels.Include(x => x.ColorSchemes).SingleOrDefaultAsync(x => x.Id == id, ct);
        if (whiteLabel is null) return Results.NotFound();
        if (!Enum.IsDefined(request.Mode))
            return Results.BadRequest(new { error = "unknown_colorscheme_mode" });
        if (request.Palette is null) return Results.BadRequest(new { error = "colorscheme_palette_required" });

        var invalidToken = FirstInvalidExtraToken(request.ExtraTokens);
        if (invalidToken is not null)
            return Results.BadRequest(new { error = "colorscheme_token_invalid", token = invalidToken });
        if (request.ExtraTokens is { Count: > MaximumExtraTokens })
            return Results.BadRequest(new { error = "colorscheme_too_many_tokens", limit = MaximumExtraTokens });

        var now = clock.GetUtcNow();
        var (saved, created) = whiteLabel.SetColorScheme(request.Mode, request.Name, request.Palette.ToPalette(),
            WriteExtraTokens(request.ExtraTokens), now);
        // The aggregate assigns the identifier, so a scheme reached only through the tenant's navigation is read as
        // an existing row. Adding it explicitly is what makes the first palette of a saved tenant an insert.
        if (created) db.ColorSchemes.Add(saved);

        var conflict = await TrySaveAsync(db, ct);
        if (conflict is null && transaction is not null) await transaction.CommitAsync(ct);
        return conflict ?? Results.Ok(new ColorSchemeSavedResponse(
            saved.Id, saved.WhiteLabelId, saved.Mode, saved.Name, created, CssUrl(whiteLabel.Slug, saved.Mode)));
    }

    /// <summary>
    /// Switches a brand off the site: every public read of it becomes <c>404</c>, in any status. Idempotent — a
    /// repeated call keeps the original moment. The fallback tenant is refused while it holds that role.
    /// </summary>
    internal static Task<IResult> DisableWhiteLabelAsync(Guid id, PredictionMarketDbContext db, TimeProvider clock,
        CancellationToken ct) => SetVisibilityAsync(id, disabled: true, db, clock, ct);

    /// <summary>Puts a switched-off brand back on the site exactly as it was. Idempotent.</summary>
    internal static Task<IResult> EnableWhiteLabelAsync(Guid id, PredictionMarketDbContext db, TimeProvider clock,
        CancellationToken ct) => SetVisibilityAsync(id, disabled: false, db, clock, ct);

    private static async Task<IResult> SetVisibilityAsync(Guid id, bool disabled, PredictionMarketDbContext db,
        TimeProvider clock, CancellationToken ct, Guid? actorId = null)
    {
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct) : null;
        // The same row lock as every other brand write, so a switch cannot interleave with an update or publication.
        await LockWhiteLabelAsync(db, id, ct);
        var whiteLabel = await db.WhiteLabels.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (whiteLabel is null) return Results.NotFound();
        if (disabled && whiteLabel.IsDefault && !whiteLabel.IsDisabled)
            return Results.Conflict(new { error = "whitelabel_default_cannot_be_disabled" });

        var now = clock.GetUtcNow();
        if (disabled) whiteLabel.Disable(now);
        else whiteLabel.Enable(now);

        if (actorId is { } actor) db.OutboxMessages.Add(AdminActionAudit.WhiteLabelAccess(actor, whiteLabel.Id, "visibility", "previous", whiteLabel.Status.ToString(), now));
        var conflict = await TrySaveAsync(db, ct);
        if (conflict is null && transaction is not null) await transaction.CommitAsync(ct);
        return conflict ?? Results.Ok(new WhiteLabelVisibilityResponse(whiteLabel.Id, whiteLabel.DisabledAt));
    }

    // ---------------------------------------------------------------- CSS rendering

    /// <summary>
    /// The token-to-variable mapping. It is declared once here and documented in <c>docs/white-label-contract.md</c>;
    /// adding a variable is a schema change, not a rendering detail.
    /// </summary>
    internal static IEnumerable<(string Variable, string Value)> CssTokens(ColorPalette palette) =>
    [
        ("--bg", palette.Background),
        ("--bg-soft", palette.BackgroundSoft),
        ("--panel", palette.Surface),
        ("--panel-raised", palette.SurfaceRaised),
        ("--line", palette.Border),
        ("--text", palette.TextPrimary),
        ("--muted", palette.TextMuted),
        ("--lime", palette.Accent),
        ("--lime-hover", palette.AccentHover),
        ("--on-accent", palette.AccentContrast),
        ("--success-copy", palette.Positive),
        ("--red", palette.Negative),
        ("--orange", palette.Warning),
        ("--cyan", palette.Info)
    ];

    /// <summary>
    /// Renders one scheme as a stylesheet scoped to its own theme mode, so both modes can be linked at once and the
    /// active <c>data-theme</c> decides which applies. The selector matches the site's own theme attribute, and the
    /// document must link this after <c>globals.css</c>: specificity is equal, so order decides.
    /// </summary>
    internal static string BuildCss(string slug, ColorScheme scheme)
    {
        var mode = scheme.Mode == ColorSchemeMode.Light ? "light" : "dark";
        var css = new StringBuilder();
        // The slug is constrained to [a-z0-9-] by the schema, so it cannot close this comment.
        css.Append("/* premarex white label ").Append(slug).Append(" / ").Append(mode).Append(" */\n");
        css.Append(":root[data-theme=\"").Append(mode).Append("\"] {\n");
        foreach (var (variable, value) in CssTokens(scheme.ToPalette()))
            css.Append("  ").Append(variable).Append(": ").Append(value).Append(";\n");
        foreach (var (variable, value) in SafeExtraTokens(scheme.ExtraTokensJson))
            css.Append("  ").Append(variable).Append(": ").Append(value).Append(";\n");
        css.Append("}\n");
        return css.ToString();
    }

    /// <summary>
    /// Re-validates stored overrides on the way out. The write path already rejects unsafe tokens, but a row can also
    /// arrive by hand or from an older release, and this response is executed by the browser as a stylesheet: an
    /// unchecked value could close the rule and inject selectors or a <c>url()</c> callback.
    /// </summary>
    internal static IEnumerable<(string Variable, string Value)> SafeExtraTokens(string? extraTokensJson)
    {
        if (string.IsNullOrWhiteSpace(extraTokensJson)) yield break;
        JsonDocument document;
        try { document = JsonDocument.Parse(extraTokensJson); }
        catch (JsonException) { yield break; }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object) yield break;
            var emitted = 0;
            foreach (var token in document.RootElement.EnumerateObject())
            {
                if (emitted == MaximumExtraTokens) yield break;
                if (token.Value.ValueKind != JsonValueKind.String) continue;
                var value = token.Value.GetString();
                if (!IsSafeTokenName(token.Name) || value is null || !IsSafeTokenValue(value)) continue;
                emitted++;
                yield return (token.Name.ToLowerInvariant(), value.Trim().ToLowerInvariant());
            }
        }
    }

    internal static bool IsSafeTokenName(string name)
    {
        var token = name?.Trim().ToLowerInvariant() ?? string.Empty;
        if (token.Length is < 3 or > 64 || !token.StartsWith("--", StringComparison.Ordinal)) return false;
        var body = token[2..];
        return char.IsAsciiLetterOrDigit(body[0])
            && body.All(character => char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character) || character == '-');
    }

    /// <summary>
    /// Only a colour literal is accepted: a hex value, or <c>rgb()</c>/<c>rgba()</c> over digits and separators.
    /// This excludes <c>;</c>, <c>}</c>, quotes, comments and <c>url(</c> by construction rather than by blocklist.
    /// </summary>
    internal static bool IsSafeTokenValue(string value)
    {
        var token = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (token.Length is 0 or > 64) return false;
        if (token[0] == '#')
            return token.Length is 4 or 5 or 7 or 9 && token[1..].All(IsHexDigit);
        var opening = token.IndexOf('(');
        if (opening < 0 || token[^1] != ')') return false;
        var function = token[..opening];
        if (function is not ("rgb" or "rgba")) return false;
        var arguments = token[(opening + 1)..^1];
        return arguments.Length > 0 && arguments.All(character =>
            char.IsAsciiDigit(character) || character is ' ' or ',' or '.' or '%' or '/');
    }

    private static bool IsHexDigit(char character) => character is >= '0' and <= '9' or >= 'a' and <= 'f';

    // ---------------------------------------------------------------- helpers

    private static async Task LockWhiteLabelAsync(PredictionMarketDbContext db, Guid id, CancellationToken ct)
    {
        if (!db.Database.IsRelational()) return;
        // Lock before materializing the aggregate. The normal UPDATE lock also interoperates with older admin
        // binaries and the operator's table-locked fallback handover. A palette always follows its parent row.
        await db.WhiteLabels.FromSqlRaw("SELECT * FROM whitelabels WHERE \"Id\" = {0} FOR UPDATE", id)
            .AsNoTracking().SingleOrDefaultAsync(ct);
    }

    internal static string CssUrl(string slug, ColorSchemeMode mode) =>
        $"/api/whitelabels/{slug}/theme.css?mode={(mode == ColorSchemeMode.Light ? "light" : "dark")}";

    /// <summary>
    /// A lookup key, not a command argument: an unusable slug is "no such tenant", so it returns null for a 404
    /// instead of raising a domain rejection.
    /// </summary>
    internal static string? NormalizeLookupSlug(string? slug)
    {
        var normalized = slug?.Trim().ToLowerInvariant() ?? string.Empty;
        return normalized.Length is 0 or > WhiteLabel.MaximumSlugLength ? null : normalized;
    }

    internal static bool TryParseMode(string? mode, out ColorSchemeMode parsed)
    {
        if (string.IsNullOrWhiteSpace(mode))
        {
            parsed = DefaultMode;
            return true;
        }

        return Enum.TryParse(mode.Trim(), ignoreCase: true, out parsed) && Enum.IsDefined(parsed);
    }

    internal static string? FirstInvalidExtraToken(IReadOnlyDictionary<string, string>? extraTokens)
    {
        if (extraTokens is null) return null;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, value) in extraTokens)
            if (!IsSafeTokenName(name) || !IsSafeTokenValue(value) || !names.Add(name.Trim().ToLowerInvariant())) return name;
        return null;
    }

    internal static string? WriteExtraTokens(IReadOnlyDictionary<string, string>? extraTokens)
    {
        if (extraTokens is null || extraTokens.Count == 0) return null;
        return JsonSerializer.Serialize(extraTokens.ToDictionary(
            token => token.Key.Trim().ToLowerInvariant(),
            token => token.Value.Trim().ToLowerInvariant()));
    }

    internal static IReadOnlyDictionary<string, string>? ReadExtraTokens(string? extraTokensJson)
    {
        if (string.IsNullOrWhiteSpace(extraTokensJson)) return null;
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(extraTokensJson);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Maps a unique-index violation onto the same conflict code the pre-check returns. The pre-check is for a clear
    /// message; this is the guard that actually holds when two operators save the same slug or host concurrently.
    /// </summary>
    private static async Task<IResult?> TrySaveAsync(PredictionMarketDbContext db, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return null;
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException { ConstraintName: "ck_brand_asset_retired" })
        {
            return Results.Conflict(new { error = "brand_asset_expired" });
        }
        catch (DbUpdateException error) when (UniqueViolationCode(error) is { } code)
        {
            return Results.Conflict(new { error = code });
        }
    }

    internal static string? UniqueViolationCode(DbUpdateException error) =>
        error.InnerException is PostgresException { SqlState: "23505" } violation
            ? violation.ConstraintName switch
            {
                "IX_whitelabels_Slug" => "whitelabel_slug_taken",
                "IX_whitelabels_Host" => "whitelabel_host_taken",
                "IX_whitelabels_IsDefault" => "whitelabel_default_taken",
                "IX_colorschemes_WhiteLabelId_Mode" => "colorscheme_mode_taken",
                _ => null
            }
            : null;
}

public sealed record WhiteLabelRequest(
    string Slug,
    string Name,
    string? Host,
    string? DefaultLocale,
    string? LogoUrl,
    string? LogoDarkUrl,
    string? FaviconUrl,
    string? SupportEmail);

public sealed record WhiteLabelUpdateRequest(
    string Name,
    string? Host,
    WhiteLabelStatus Status,
    string? DefaultLocale,
    string? LogoUrl,
    string? LogoDarkUrl,
    string? FaviconUrl,
    string? SupportEmail);

public sealed record ColorSchemeRequest(
    ColorSchemeMode Mode,
    string Name,
    ColorPalettePayload? Palette,
    IReadOnlyDictionary<string, string>? ExtraTokens);

/// <summary>
/// One save from the self-service constructor: the brand and every palette it designed, in a single request, so a
/// participant's click either stores the whole brand or none of it. There is no host and no status: a draft never
/// serves a domain.
/// </summary>
public sealed record WhiteLabelDraftRequest(
    string Name,
    string? Slug,
    string? DefaultLocale,
    string? LogoUrl,
    string? LogoDarkUrl,
    string? FaviconUrl,
    string? SupportEmail,
    IReadOnlyList<ColorSchemeRequest> ColorSchemes);

/// <summary>The wire shape of a palette, used in both directions so the two never drift apart.</summary>
public sealed record ColorPalettePayload(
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
    public static ColorPalettePayload From(ColorPalette palette) => new(
        palette.Background, palette.BackgroundSoft, palette.Surface, palette.SurfaceRaised, palette.Border,
        palette.TextPrimary, palette.TextMuted, palette.Accent, palette.AccentHover, palette.AccentContrast,
        palette.Positive, palette.Negative, palette.Warning, palette.Info);

    public ColorPalette ToPalette() => new(
        Background, BackgroundSoft, Surface, SurfaceRaised, Border, TextPrimary, TextMuted,
        Accent, AccentHover, AccentContrast, Positive, Negative, Warning, Info);
}

internal sealed record WhiteLabelCreatedResponse(Guid Id, string Slug, WhiteLabelStatus Status);

/// <summary>
/// The result of a palette save. <c>Created</c> distinguishes the first palette of a mode from a replacement, which
/// is the only observable difference between the two outcomes of an upsert.
/// </summary>
internal sealed record ColorSchemeSavedResponse(
    Guid Id,
    Guid WhiteLabelId,
    ColorSchemeMode Mode,
    string Name,
    bool Created,
    string CssUrl);

internal sealed record ColorSchemeLink(ColorSchemeMode Mode, string Name, string CssUrl, DateTimeOffset UpdatedAt);

internal sealed record WhiteLabelPreviewSchemeResponse(
    ColorSchemeMode Mode,
    string Name,
    ColorPalettePayload Palette,
    IReadOnlyDictionary<string, string>? ExtraTokens,
    DateTimeOffset UpdatedAt);

/// <summary>
/// A brand addressed by its identifier, in any status. It carries no owner, host or fallback flag: the identifier is
/// a preview capability handed to whoever built the brand, not proof of operator access.
/// </summary>
internal sealed record WhiteLabelPreviewResponse(
    Guid Id,
    string Slug,
    string Name,
    WhiteLabelStatus Status,
    string DefaultLocale,
    string? LogoUrl,
    string? LogoDarkUrl,
    string? FaviconUrl,
    string? SupportEmail,
    IReadOnlyList<WhiteLabelPreviewSchemeResponse> ColorSchemes,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

internal sealed record WhiteLabelDraftResponse(
    Guid Id,
    string Slug,
    string Name,
    WhiteLabelStatus Status,
    string PreviewPath,
    IReadOnlyList<WhiteLabelPreviewSchemeResponse> ColorSchemes,
    DateTimeOffset UpdatedAt);

internal sealed record WhiteLabelResponse(
    Guid Id,
    string Slug,
    string Name,
    string? Host,
    WhiteLabelStatus Status,
    bool IsDefault,
    string DefaultLocale,
    string? LogoUrl,
    string? LogoDarkUrl,
    string? FaviconUrl,
    string? SupportEmail,
    IReadOnlyList<ColorSchemeLink> ColorSchemes,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

internal sealed record AdminColorSchemeResponse(
    Guid Id,
    ColorSchemeMode Mode,
    string Name,
    ColorPalettePayload Palette,
    IReadOnlyDictionary<string, string>? ExtraTokens,
    string CssUrl,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>The result of switching a brand on or off the site; <c>DisabledAt</c> is <c>null</c> while it is shown.</summary>
internal sealed record WhiteLabelVisibilityResponse(Guid Id, DateTimeOffset? DisabledAt);

internal sealed record AdminWhiteLabelResponse(
    Guid Id,
    string Slug,
    string Name,
    string? Host,
    WhiteLabelStatus Status,
    bool IsDefault,
    string DefaultLocale,
    string? LogoUrl,
    string? LogoDarkUrl,
    string? FaviconUrl,
    string? SupportEmail,
    DateTimeOffset? DisabledAt,
    Guid? OwnerUserId,
    string? OwnerHandle,
    string? OwnerDisplayName,
    string PreviewPath,
    IReadOnlyList<AdminColorSchemeResponse> ColorSchemes,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>
/// The bounded tenant catalog. <c>Total</c> is the real row count, so a caller can tell that <c>Limit</c> cut the
/// list rather than seeing a silently short array.
/// </summary>
internal sealed record AdminWhiteLabelListResponse(
    int Total,
    int Limit,
    IReadOnlyList<AdminWhiteLabelResponse> Items);
