using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Api;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Media;
using PredictionMarket.Domain.Branding;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api.Tests;

/// <summary>
/// The self-service constructor surface: a participant may build and preview a brand, only an operator may publish
/// one. Every test here exists to hold one half of that split.
/// </summary>
public sealed class WhiteLabelConstructorContractTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeProvider Clock = new FixedClock(Now);

    [Fact]
    public async Task A_constructor_save_stores_an_unpublished_brand_owned_by_its_author()
    {
        await using var db = CreateDb();
        var author = Guid.NewGuid();

        var result = await WhiteLabelEndpoints.CreateDraftAsync(
            Draft("  Мой Бренд  ", ColorSchemeMode.Dark), Principal(author), db, Clock, CancellationToken.None);

        Assert.Equal(201, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        var stored = await db.WhiteLabels.AsNoTracking().Include(x => x.ColorSchemes).SingleAsync();
        Assert.Equal("Мой Бренд", stored.Name);
        Assert.Equal(WhiteLabelStatus.Draft, stored.Status);
        Assert.Equal(author, stored.OwnerUserId);
        // A draft never serves a domain, so a constructor save cannot bring a host with it.
        Assert.Null(stored.Host);
        Assert.False(stored.IsDefault);
        Assert.Equal("moi-brend", stored.Slug);
        Assert.Equal($"/white-labels/{stored.Id}", Body(result).GetProperty("PreviewPath").GetString());
        var scheme = Assert.Single(stored.ColorSchemes);
        Assert.Equal(ColorSchemeMode.Dark, scheme.Mode);
        Assert.Equal("#c9ff65", scheme.Accent);
    }

    [Fact]
    public async Task A_second_brand_with_the_same_derived_slug_is_disambiguated_rather_than_refused()
    {
        await using var db = CreateDb();

        var first = await WhiteLabelEndpoints.CreateDraftAsync(
            Draft("Solaris", ColorSchemeMode.Dark), Principal(Guid.NewGuid()), db, Clock, CancellationToken.None);
        var second = await WhiteLabelEndpoints.CreateDraftAsync(
            Draft("Solaris", ColorSchemeMode.Dark), Principal(Guid.NewGuid()), db, Clock, CancellationToken.None);

        Assert.Equal(201, Assert.IsAssignableFrom<IStatusCodeHttpResult>(first).StatusCode);
        Assert.Equal(201, Assert.IsAssignableFrom<IStatusCodeHttpResult>(second).StatusCode);
        var slugs = await db.WhiteLabels.AsNoTracking().Select(x => x.Slug).ToListAsync();
        Assert.Equal(2, slugs.Distinct().Count());
        Assert.Contains("solaris", slugs);
        Assert.All(slugs, slug => Assert.Equal(slug, WhiteLabel.NormalizeSlug(slug)));
    }

    [Fact]
    public async Task An_explicitly_requested_slug_that_is_taken_is_a_conflict()
    {
        await using var db = CreateDb();
        AddTenant(db, "solaris", "solaris.example");
        await db.SaveChangesAsync();

        var result = await WhiteLabelEndpoints.CreateDraftAsync(
            Draft("Solaris", ColorSchemeMode.Dark) with { Slug = "solaris" },
            Principal(Guid.NewGuid()), db, Clock, CancellationToken.None);

        Assert.Equal("whitelabel_slug_taken", ErrorCode(result));
    }

    [Fact]
    public async Task One_author_cannot_keep_more_drafts_than_the_bound()
    {
        await using var db = CreateDb();
        var author = Guid.NewGuid();
        for (var index = 0; index < WhiteLabelEndpoints.MaximumDraftsPerUser; index++)
        {
            var created = await WhiteLabelEndpoints.CreateDraftAsync(
                Draft($"Brand {index}", ColorSchemeMode.Dark), Principal(author), db, Clock, CancellationToken.None);
            Assert.Equal(201, Assert.IsAssignableFrom<IStatusCodeHttpResult>(created).StatusCode);
        }

        var refused = await WhiteLabelEndpoints.CreateDraftAsync(
            Draft("One too many", ColorSchemeMode.Dark), Principal(author), db, Clock, CancellationToken.None);
        // The bound is per author, so somebody else is unaffected by a neighbour who filled theirs.
        var neighbour = await WhiteLabelEndpoints.CreateDraftAsync(
            Draft("Neighbour", ColorSchemeMode.Dark), Principal(Guid.NewGuid()), db, Clock, CancellationToken.None);

        Assert.Equal("whitelabel_draft_limit_reached", ErrorCode(refused));
        Assert.Equal(201, Assert.IsAssignableFrom<IStatusCodeHttpResult>(neighbour).StatusCode);
    }

    [Fact]
    public async Task Re_saving_replaces_an_own_draft_instead_of_leaving_a_trail_of_near_identical_brands()
    {
        await using var db = CreateDb();
        var author = Guid.NewGuid();
        await WhiteLabelEndpoints.CreateDraftAsync(
            Draft("Solaris", ColorSchemeMode.Dark), Principal(author), db, Clock, CancellationToken.None);
        db.ChangeTracker.Clear();
        var id = await db.WhiteLabels.AsNoTracking().Select(x => x.Id).SingleAsync();
        var later = Now.AddMinutes(4);

        var result = await WhiteLabelEndpoints.UpdateDraftAsync(id,
            Draft("Solaris Markets", ColorSchemeMode.Dark) with { SupportEmail = "ops@solaris.example" },
            Principal(author), db, new FixedClock(later), CancellationToken.None);

        Assert.Equal(200, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        db.ChangeTracker.Clear();
        var stored = await db.WhiteLabels.AsNoTracking().Include(x => x.ColorSchemes).SingleAsync();
        Assert.Equal("Solaris Markets", stored.Name);
        Assert.Equal("ops@solaris.example", stored.SupportEmail);
        Assert.Single(stored.ColorSchemes);
        Assert.Equal(later, stored.UpdatedAt);
    }

    /// <summary>
    /// Designing a second theme adds a palette rather than replacing the first, so a brand can end up with both a
    /// dark and a light scheme without the author filling in a theme they never asked for.
    /// </summary>
    [Fact]
    public async Task Saving_a_second_theme_keeps_the_first_one()
    {
        await using var db = CreateDb();
        var author = Guid.NewGuid();
        await WhiteLabelEndpoints.CreateDraftAsync(
            Draft("Solaris", ColorSchemeMode.Dark), Principal(author), db, Clock, CancellationToken.None);
        db.ChangeTracker.Clear();
        var id = await db.WhiteLabels.AsNoTracking().Select(x => x.Id).SingleAsync();

        await WhiteLabelEndpoints.UpdateDraftAsync(id, Draft("Solaris", ColorSchemeMode.Light),
            Principal(author), db, Clock, CancellationToken.None);

        db.ChangeTracker.Clear();
        var stored = await db.WhiteLabels.AsNoTracking().Include(x => x.ColorSchemes).SingleAsync();
        Assert.Equal(2, stored.ColorSchemes.Count);
        Assert.Equal([ColorSchemeMode.Light, ColorSchemeMode.Dark], stored.ColorSchemes.Select(x => x.Mode).Order());
    }

    [Fact]
    public async Task A_draft_somebody_else_owns_or_an_operator_published_is_reported_as_absent()
    {
        await using var db = CreateDb();
        var author = Guid.NewGuid();
        await WhiteLabelEndpoints.CreateDraftAsync(
            Draft("Solaris", ColorSchemeMode.Dark), Principal(author), db, Clock, CancellationToken.None);
        db.ChangeTracker.Clear();
        var id = await db.WhiteLabels.AsNoTracking().Select(x => x.Id).SingleAsync();

        var stranger = await WhiteLabelEndpoints.UpdateDraftAsync(id, Draft("Hijacked", ColorSchemeMode.Dark),
            Principal(Guid.NewGuid()), db, Clock, CancellationToken.None);
        var missing = await WhiteLabelEndpoints.UpdateDraftAsync(Guid.NewGuid(), Draft("Nowhere", ColorSchemeMode.Dark),
            Principal(author), db, Clock, CancellationToken.None);

        Assert.Equal(404, Assert.IsAssignableFrom<IStatusCodeHttpResult>(stranger).StatusCode);
        Assert.Equal(404, Assert.IsAssignableFrom<IStatusCodeHttpResult>(missing).StatusCode);
        db.ChangeTracker.Clear();
        Assert.Equal("Solaris", await db.WhiteLabels.AsNoTracking().Select(x => x.Name).SingleAsync());

        // Once an operator publishes it, the constructor no longer owns it, so even the author is refused.
        var published = await db.WhiteLabels.SingleAsync();
        published.SetHost("solaris.example", Now);
        published.Activate(Now);
        await db.SaveChangesAsync();
        var afterPublication = await WhiteLabelEndpoints.UpdateDraftAsync(id, Draft("Renamed", ColorSchemeMode.Dark),
            Principal(author), db, Clock, CancellationToken.None);

        Assert.Equal(404, Assert.IsAssignableFrom<IStatusCodeHttpResult>(afterPublication).StatusCode);
    }

    [Fact]
    public async Task A_constructor_owner_can_upload_a_logo_only_to_its_own_editable_draft()
    {
        await using var db = CreateDb();
        var author = Guid.NewGuid();
        await WhiteLabelEndpoints.CreateDraftAsync(Draft("Solaris", ColorSchemeMode.Dark), Principal(author), db, Clock, CancellationToken.None);
        db.ChangeTracker.Clear();
        var id = await db.WhiteLabels.AsNoTracking().Select(x => x.Id).SingleAsync();
        var storage = new TestMediaStorage();
        await using var content = new MemoryStream([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var file = new FormFile(content, 0, content.Length, "file", "logo.png") { Headers = new HeaderDictionary(), ContentType = "image/png" };

        var uploaded = await MediaEndpoints.UploadWhiteLabelDraftMediaAsync(id, "logo", file, Principal(author), db, storage, CancellationToken.None);
        var stranger = await MediaEndpoints.UploadWhiteLabelDraftMediaAsync(id, "favicon", file, Principal(Guid.NewGuid()), db, storage, CancellationToken.None);

        Assert.Equal(200, Assert.IsAssignableFrom<IStatusCodeHttpResult>(uploaded).StatusCode);
        Assert.Equal($"/api/media/{storage.ObjectName}", Body(uploaded).GetProperty("mediaUrl").GetString());
        Assert.NotEqual($"white-labels/{id:D}/logo.png", storage.ObjectName);
        Assert.True(MediaObjectNameValidator.TryValidate(storage.ObjectName, out _));
        Assert.Equal("image/png", storage.ContentType);
        Assert.Equal(404, Assert.IsAssignableFrom<IStatusCodeHttpResult>(stranger).StatusCode);
    }

    [Fact]
    public void Media_versions_preserve_old_URLs_and_deduplicate_identical_retries()
    {
        var id = Guid.NewGuid();
        byte[] original = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1];
        byte[] replacement = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 2];
        var first = MediaEndpoints.WhiteLabelMediaObjectName(id, "logo", original, "png");
        Assert.Equal(first, MediaEndpoints.WhiteLabelMediaObjectName(id, "logo", original, "png"));
        Assert.NotEqual(first, MediaEndpoints.WhiteLabelMediaObjectName(id, "logo", replacement, "png"));
        Assert.NotEqual(first, MediaEndpoints.WhiteLabelMediaObjectName(Guid.NewGuid(), "logo", original, "png"));
        Assert.NotEqual(first, MediaEndpoints.WhiteLabelMediaObjectName(id, "favicon", original, "png"));
        Assert.NotEqual($"white-labels/{id:D}/logo.png", first);
        Assert.True(MediaObjectNameValidator.TryValidate(first, out _));
        Assert.True(MediaObjectNameValidator.TryValidate($"white-labels/{id:D}/logo.png", out _));
    }

    [Fact]
    public async Task A_save_with_no_palette_a_repeated_theme_or_an_unsafe_token_writes_nothing()
    {
        await using var db = CreateDb();
        var author = Guid.NewGuid();
        var dark = Draft("Solaris", ColorSchemeMode.Dark).ColorSchemes[0];

        var empty = await WhiteLabelEndpoints.CreateDraftAsync(
            Draft("Solaris", ColorSchemeMode.Dark) with { ColorSchemes = [] },
            Principal(author), db, Clock, CancellationToken.None);
        var repeated = await WhiteLabelEndpoints.CreateDraftAsync(
            Draft("Solaris", ColorSchemeMode.Dark) with { ColorSchemes = [dark, dark] },
            Principal(author), db, Clock, CancellationToken.None);
        var unknownMode = await WhiteLabelEndpoints.CreateDraftAsync(
            Draft("Solaris", ColorSchemeMode.Dark) with { ColorSchemes = [dark with { Mode = (ColorSchemeMode)7 }] },
            Principal(author), db, Clock, CancellationToken.None);
        var unsafeToken = await WhiteLabelEndpoints.CreateDraftAsync(
            Draft("Solaris", ColorSchemeMode.Dark) with
            {
                ColorSchemes = [dark with { ExtraTokens = new Dictionary<string, string> { ["--track"] = "url(https://attacker.test)" } }],
            },
            Principal(author), db, Clock, CancellationToken.None);

        Assert.Equal("colorscheme_palette_required", ErrorCode(empty));
        Assert.Equal("colorscheme_duplicate_mode", ErrorCode(repeated));
        Assert.Equal("unknown_colorscheme_mode", ErrorCode(unknownMode));
        Assert.Equal("colorscheme_token_invalid", ErrorCode(unsafeToken));
        Assert.Empty(await db.WhiteLabels.ToListAsync());
    }

    [Theory]
    [InlineData("Мой Бренд", "moi-brend")]
    [InlineData("Solaris Markets", "solaris-markets")]
    [InlineData("  ЖЁЛТЫЙ щит  ", "zheltyi-schit")]
    [InlineData("Bränd 2026!", "br-nd-2026")]
    [InlineData("!!!", "brand")]
    [InlineData("я", "ya")]
    [InlineData("", "brand")]
    public void A_brand_name_becomes_a_usable_slug(string name, string expected)
    {
        var slug = WhiteLabelEndpoints.SlugFromName(name);

        Assert.Equal(expected, slug);
        // Whatever a name contains, the derived key must satisfy the schema's own slug constraint.
        Assert.Equal(slug, WhiteLabel.NormalizeSlug(slug));
    }

    [Fact]
    public async Task The_preview_route_serves_an_unpublished_brand_but_not_an_unknown_one()
    {
        await using var db = CreateDb();
        var draft = AddTenant(db, "partner-draft", null);
        draft.SetColorScheme(ColorSchemeMode.Dark, "Draft dark", Palette(), "{\"--track\":\"#273034\"}", Now);
        await db.SaveChangesAsync();

        var found = Body(await WhiteLabelEndpoints.GetWhiteLabelPreviewAsync(draft.Id, db, CancellationToken.None));
        var unknown = await WhiteLabelEndpoints.GetWhiteLabelPreviewAsync(Guid.NewGuid(), db, CancellationToken.None);

        Assert.Equal("Draft", found.GetProperty("Status").GetString());
        Assert.Equal("partner-draft", found.GetProperty("Slug").GetString());
        var scheme = Assert.Single(found.GetProperty("ColorSchemes").EnumerateArray().ToArray());
        Assert.Equal("Dark", scheme.GetProperty("Mode").GetString());
        Assert.Equal("#c9ff65", scheme.GetProperty("Palette").GetProperty("Accent").GetString());
        Assert.Equal("#273034", scheme.GetProperty("ExtraTokens").GetProperty("--track").GetString());
        // The identifier is a preview capability, not operator access: it must not hand back owner or host.
        Assert.False(found.TryGetProperty("OwnerUserId", out _));
        Assert.False(found.TryGetProperty("Host", out _));
        Assert.False(found.TryGetProperty("IsDefault", out _));
        Assert.Equal(404, Assert.IsAssignableFrom<IStatusCodeHttpResult>(unknown).StatusCode);
    }

    [Fact]
    public async Task The_admin_catalog_names_the_author_of_a_constructor_brand()
    {
        await using var db = CreateDb();
        var author = User.Register("nova@example.test", "nova_trader", "Nova Trader", Now);
        db.Users.Add(author);
        await db.SaveChangesAsync();
        await WhiteLabelEndpoints.CreateDraftAsync(
            Draft("Solaris", ColorSchemeMode.Dark), Principal(author.Id), db, Clock, CancellationToken.None);
        AddTenant(db, "operator-made", "operator.example");
        await db.SaveChangesAsync();

        var catalog = await WhiteLabelEndpoints.LoadWhiteLabelsAsync(db, CancellationToken.None);

        var selfService = Assert.Single(catalog.Items, item => item.OwnerUserId is not null);
        Assert.Equal(author.Id, selfService.OwnerUserId);
        Assert.Equal("nova_trader", selfService.OwnerHandle);
        Assert.Equal("Nova Trader", selfService.OwnerDisplayName);
        Assert.Equal($"/white-labels/{selfService.Id}", selfService.PreviewPath);
        var operatorMade = Assert.Single(catalog.Items, item => item.OwnerUserId is null);
        Assert.Null(operatorMade.OwnerHandle);
    }

    // ---------------------------------------------------------------- helpers

    private static ClaimsPrincipal Principal(Guid userId) =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "test"));

    private static WhiteLabelDraftRequest Draft(string name, ColorSchemeMode mode) => new(
        name, null, "ru", null, null, null, null,
        [new ColorSchemeRequest(mode, $"{name.Trim()} {mode}", Payload(), null)]);

    private static PredictionMarketDbContext CreateDb() => new(
        new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"whitelabel-constructor-{Guid.NewGuid():N}").Options);

    private static WhiteLabel AddTenant(PredictionMarketDbContext db, string slug, string? host)
    {
        var tenant = WhiteLabel.Create(slug, slug, host, "ru", Now);
        if (host is not null) tenant.Activate(Now);
        db.WhiteLabels.Add(tenant);
        return tenant;
    }

    private static ColorPalette Palette() => Payload().ToPalette();

    private static ColorPalettePayload Payload() => new(
        Background: "#080b0d",
        BackgroundSoft: "#0d1114",
        Surface: "#111619",
        SurfaceRaised: "#151b1f",
        Border: "#263036",
        TextPrimary: "#f1f4ed",
        TextMuted: "#8d9a9f",
        Accent: "#c9ff65",
        AccentHover: "#d7ff8b",
        AccentContrast: "#0a1005",
        Positive: "#bbd78e",
        Negative: "#ff7474",
        Warning: "#ffb86b",
        Info: "#6ee7ff");

    private static readonly JsonSerializerOptions WireOptions = new() { Converters = { new JsonStringEnumConverter() } };

    private static JsonElement Body(IResult result) =>
        JsonSerializer.SerializeToElement(Assert.IsAssignableFrom<IValueHttpResult>(result).Value, WireOptions);

    private static string? ErrorCode(IResult result) =>
        Body(result).TryGetProperty("error", out var error) ? error.GetString() : null;

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class TestMediaStorage : IMediaStorage
    {
        public string? ObjectName { get; private set; }
        public string? ContentType { get; private set; }

        public Task PutAsync(string objectName, ReadOnlyMemory<byte> content, string contentType, CancellationToken cancellationToken = default)
        {
            ObjectName = objectName;
            ContentType = contentType;
            return Task.CompletedTask;
        }

        public Task<MediaBlob?> GetAsync(string objectName, CancellationToken cancellationToken = default) => Task.FromResult<MediaBlob?>(null);
    }
}
