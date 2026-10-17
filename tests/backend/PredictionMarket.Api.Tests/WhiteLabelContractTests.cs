using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Api;
using PredictionMarket.Domain.Branding;
using PredictionMarket.Domain.Common;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api.Tests;

public sealed class WhiteLabelContractTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeProvider Clock = new FixedClock(Now);

    // ---------------------------------------------------------------- writes

    [Fact]
    public async Task Creating_a_tenant_normalizes_its_identity_and_leaves_it_unpublished()
    {
        await using var db = CreateDb();

        var result = await WhiteLabelEndpoints.CreateWhiteLabelAsync(
            new WhiteLabelRequest("  Partner-One  ", "  Partner One  ", " Brand.Example.COM ", "EN",
                "  https://cdn.example.test/logo.svg ", null, null, " support@example.test "),
            db, Clock, CancellationToken.None);

        var created = Assert.IsType<Created<WhiteLabelCreatedResponse>>(result);
        Assert.Equal(201, created.StatusCode);
        var stored = await db.WhiteLabels.AsNoTracking().SingleAsync();
        Assert.Equal("partner-one", stored.Slug);
        Assert.Equal("Partner One", stored.Name);
        Assert.Equal("brand.example.com", stored.Host);
        Assert.Equal("en", stored.DefaultLocale);
        Assert.Equal(WhiteLabelStatus.Draft, stored.Status);
        Assert.Equal("https://cdn.example.test/logo.svg", stored.LogoUrl);
        Assert.Equal("support@example.test", stored.SupportEmail);
        Assert.Equal("/api/whitelabels/partner-one", created.Location);
    }

    [Fact]
    public async Task A_slug_or_host_already_in_use_is_a_conflict()
    {
        await using var db = CreateDb();
        AddTenant(db, "partner-one", "one.example.com", WhiteLabelStatus.Active);
        await db.SaveChangesAsync();

        var sameSlug = await WhiteLabelEndpoints.CreateWhiteLabelAsync(
            new WhiteLabelRequest("partner-one", "Partner one", "other.example.com", null, null, null, null, null),
            db, Clock, CancellationToken.None);
        var sameHost = await WhiteLabelEndpoints.CreateWhiteLabelAsync(
            new WhiteLabelRequest("partner-two", "Partner two", "one.example.com", null, null, null, null, null),
            db, Clock, CancellationToken.None);

        Assert.Equal("whitelabel_slug_taken", ErrorCode(sameSlug));
        Assert.Equal("whitelabel_host_taken", ErrorCode(sameHost));
        Assert.Equal(1, await db.WhiteLabels.CountAsync());
    }

    [Fact]
    public async Task An_invalid_slug_or_host_is_a_domain_rejection_rather_than_a_stored_row()
    {
        await using var db = CreateDb();

        await Assert.ThrowsAsync<DomainException>(() => WhiteLabelEndpoints.CreateWhiteLabelAsync(
            new WhiteLabelRequest("partner one", "Partner one", null, null, null, null, null, null),
            db, Clock, CancellationToken.None));
        await Assert.ThrowsAsync<DomainException>(() => WhiteLabelEndpoints.CreateWhiteLabelAsync(
            new WhiteLabelRequest("partner-one", "Partner one", "https://brand.example.com", null, null, null, null, null),
            db, Clock, CancellationToken.None));

        Assert.Empty(await db.WhiteLabels.ToListAsync());
    }

    [Fact]
    public async Task Updating_a_draft_tenant_can_publish_it()
    {
        await using var db = CreateDb();
        var tenant = AddTenant(db, "partner-one", null, WhiteLabelStatus.Draft);
        await db.SaveChangesAsync();

        var result = await WhiteLabelEndpoints.UpdateWhiteLabelAsync(tenant.Id,
            new WhiteLabelUpdateRequest("Partner One", "brand.example.com", WhiteLabelStatus.Active, "en",
                null, null, null, null),
            db, Clock, CancellationToken.None);

        Assert.Equal(204, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        db.ChangeTracker.Clear();
        var stored = await db.WhiteLabels.AsNoTracking().SingleAsync();
        Assert.Equal(WhiteLabelStatus.Active, stored.Status);
        Assert.Equal("brand.example.com", stored.Host);
        Assert.Equal("en", stored.DefaultLocale);
    }

    [Fact]
    public async Task A_published_tenant_cannot_be_rewound_to_draft_or_lose_its_host()
    {
        await using var db = CreateDb();
        var tenant = AddTenant(db, "partner-one", "brand.example.com", WhiteLabelStatus.Active);
        await db.SaveChangesAsync();

        var toDraft = await WhiteLabelEndpoints.UpdateWhiteLabelAsync(tenant.Id,
            new WhiteLabelUpdateRequest("Partner One", "brand.example.com", WhiteLabelStatus.Draft, null,
                null, null, null, null),
            db, Clock, CancellationToken.None);
        Assert.Equal("whitelabel_cannot_return_to_draft", ErrorCode(toDraft));

        await Assert.ThrowsAsync<DomainException>(() => WhiteLabelEndpoints.UpdateWhiteLabelAsync(tenant.Id,
            new WhiteLabelUpdateRequest("Partner One", null, WhiteLabelStatus.Active, null, null, null, null, null),
            db, Clock, CancellationToken.None));

        db.ChangeTracker.Clear();
        var stored = await db.WhiteLabels.AsNoTracking().SingleAsync();
        Assert.Equal(WhiteLabelStatus.Active, stored.Status);
        Assert.Equal("brand.example.com", stored.Host);
    }

    [Fact]
    public async Task Taking_a_host_that_another_tenant_serves_is_a_conflict()
    {
        await using var db = CreateDb();
        AddTenant(db, "partner-one", "one.example.com", WhiteLabelStatus.Active);
        var second = AddTenant(db, "partner-two", "two.example.com", WhiteLabelStatus.Active);
        await db.SaveChangesAsync();

        var result = await WhiteLabelEndpoints.UpdateWhiteLabelAsync(second.Id,
            new WhiteLabelUpdateRequest("Partner Two", "one.example.com", WhiteLabelStatus.Active, null,
                null, null, null, null),
            db, Clock, CancellationToken.None);

        Assert.Equal("whitelabel_host_taken", ErrorCode(result));
    }

    [Fact]
    public async Task Saving_a_palette_twice_for_one_mode_replaces_it_instead_of_adding_a_second()
    {
        await using var db = CreateDb();
        var tenant = AddTenant(db, "partner-one", "brand.example.com", WhiteLabelStatus.Active);
        await db.SaveChangesAsync();

        var first = await WhiteLabelEndpoints.SaveColorSchemeAsync(tenant.Id,
            new ColorSchemeRequest(ColorSchemeMode.Dark, "Partner dark", Payload(), null),
            db, Clock, CancellationToken.None);
        var second = await WhiteLabelEndpoints.SaveColorSchemeAsync(tenant.Id,
            new ColorSchemeRequest(ColorSchemeMode.Dark, "Partner dark v2", Payload() with { Accent = "#00FF00" },
                new Dictionary<string, string> { ["--track"] = "#273034" }),
            db, Clock, CancellationToken.None);

        Assert.True(Body(first).GetProperty("Created").GetBoolean());
        Assert.False(Body(second).GetProperty("Created").GetBoolean());
        Assert.Equal("/api/whitelabels/partner-one/theme.css?mode=dark", Body(second).GetProperty("CssUrl").GetString());
        db.ChangeTracker.Clear();
        var stored = Assert.Single(await db.ColorSchemes.AsNoTracking().ToListAsync());
        Assert.Equal("Partner dark v2", stored.Name);
        Assert.Equal("#00ff00", stored.Accent);
        Assert.Contains("--track", stored.ExtraTokensJson!);
    }

    [Fact]
    public async Task A_palette_for_an_unknown_tenant_is_not_found()
    {
        await using var db = CreateDb();

        var result = await WhiteLabelEndpoints.SaveColorSchemeAsync(Guid.NewGuid(),
            new ColorSchemeRequest(ColorSchemeMode.Dark, "Partner dark", Payload(), null),
            db, Clock, CancellationToken.None);

        Assert.Equal(404, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
    }

    [Theory]
    [InlineData("--track", "red")]
    [InlineData("--track", "#fff; } body { display: none")]
    [InlineData("--track", "url(https://attacker.test/beacon)")]
    [InlineData("track", "#273034")]
    [InlineData("--tr ack", "#273034")]
    public async Task An_override_that_is_not_a_plain_colour_is_refused_at_the_boundary(string name, string value)
    {
        await using var db = CreateDb();
        var tenant = AddTenant(db, "partner-one", "brand.example.com", WhiteLabelStatus.Active);
        await db.SaveChangesAsync();

        var result = await WhiteLabelEndpoints.SaveColorSchemeAsync(tenant.Id,
            new ColorSchemeRequest(ColorSchemeMode.Dark, "Partner dark", Payload(),
                new Dictionary<string, string> { [name] = value }),
            db, Clock, CancellationToken.None);

        Assert.Equal("colorscheme_token_invalid", ErrorCode(result));
        Assert.Empty(await db.ColorSchemes.ToListAsync());
    }

    // ---------------------------------------------------------------- reads

    [Fact]
    public async Task Only_an_active_tenant_is_public_and_it_carries_a_stylesheet_url_per_mode()
    {
        await using var db = CreateDb();
        var active = AddTenant(db, "partner-one", "one.example.com", WhiteLabelStatus.Active);
        active.SetColorScheme(ColorSchemeMode.Dark, "Partner dark", Palette(), null, Now);
        active.SetColorScheme(ColorSchemeMode.Light, "Partner light", Palette(), null, Now);
        AddTenant(db, "partner-draft", null, WhiteLabelStatus.Draft);
        AddTenant(db, "partner-off", "off.example.com", WhiteLabelStatus.Suspended);
        await db.SaveChangesAsync();

        var found = Body(await WhiteLabelEndpoints.GetWhiteLabelAsync("  Partner-One ", db, CancellationToken.None));
        var draft = await WhiteLabelEndpoints.GetWhiteLabelAsync("partner-draft", db, CancellationToken.None);
        var suspended = await WhiteLabelEndpoints.GetWhiteLabelAsync("partner-off", db, CancellationToken.None);
        var unknown = await WhiteLabelEndpoints.GetWhiteLabelAsync("nobody", db, CancellationToken.None);

        Assert.Equal("partner-one", found.GetProperty("Slug").GetString());
        Assert.Equal("Active", found.GetProperty("Status").GetString());
        var links = found.GetProperty("ColorSchemes").EnumerateArray().ToArray();
        Assert.Equal(["Light", "Dark"], links.Select(link => link.GetProperty("Mode").GetString()!));
        Assert.Equal("/api/whitelabels/partner-one/theme.css?mode=light", links[0].GetProperty("CssUrl").GetString());
        Assert.Equal("/api/whitelabels/partner-one/theme.css?mode=dark", links[1].GetProperty("CssUrl").GetString());
        Assert.All(new[] { draft, suspended, unknown }, result =>
            Assert.Equal(404, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode));
    }

    [Fact]
    public async Task The_stylesheet_maps_every_token_onto_the_site_variable_it_owns()
    {
        await using var db = CreateDb();
        var tenant = AddTenant(db, "partner-one", "one.example.com", WhiteLabelStatus.Active);
        tenant.SetColorScheme(ColorSchemeMode.Dark, "Partner dark", Palette(),
            "{\"--track\":\"#273034\"}", Now);
        await db.SaveChangesAsync();

        var http = new DefaultHttpContext();
        var result = await WhiteLabelEndpoints.GetColorSchemeCssAsync("partner-one", "dark", http, db, CancellationToken.None);

        var content = Assert.IsType<ContentHttpResult>(result);
        Assert.Equal("text/css; charset=utf-8", content.ContentType);
        var css = content.ResponseContent!;
        Assert.StartsWith("/* premarex white label partner-one / dark */", css, StringComparison.Ordinal);
        Assert.Contains(":root[data-theme=\"dark\"] {", css, StringComparison.Ordinal);
        Assert.Contains("--bg: #080b0d;", css, StringComparison.Ordinal);
        Assert.Contains("--panel-raised: #151b1f;", css, StringComparison.Ordinal);
        Assert.Contains("--lime: #c9ff65;", css, StringComparison.Ordinal);
        Assert.Contains("--on-accent: #0a1005;", css, StringComparison.Ordinal);
        Assert.Contains("--success-copy: #bbd78e;", css, StringComparison.Ordinal);
        Assert.Contains("--cyan: #6ee7ff;", css, StringComparison.Ordinal);
        Assert.Contains("--track: #273034;", css, StringComparison.Ordinal);
        Assert.EndsWith("}\n", css, StringComparison.Ordinal);
        // Every named token reaches the stylesheet; a missing one would silently fall back to the built-in palette.
        Assert.Equal(ColorPalette.TokenNames.Length,
            WhiteLabelEndpoints.CssTokens(Palette().Normalize()).Count());
        Assert.Equal("public, max-age=60", http.Response.Headers.CacheControl.ToString());
    }

    [Fact]
    public async Task The_stylesheet_is_not_resent_while_the_palette_is_unchanged()
    {
        await using var db = CreateDb();
        var tenant = AddTenant(db, "partner-one", "one.example.com", WhiteLabelStatus.Active);
        tenant.SetColorScheme(ColorSchemeMode.Dark, "Partner dark", Palette(), null, Now);
        await db.SaveChangesAsync();

        var first = new DefaultHttpContext();
        await WhiteLabelEndpoints.GetColorSchemeCssAsync("partner-one", "dark", first, db, CancellationToken.None);
        var etag = first.Response.Headers.ETag.ToString();

        var repeat = new DefaultHttpContext();
        repeat.Request.Headers.IfNoneMatch = etag;
        var cached = await WhiteLabelEndpoints.GetColorSchemeCssAsync("partner-one", "dark", repeat, db, CancellationToken.None);

        Assert.False(string.IsNullOrWhiteSpace(etag));
        Assert.Equal(304, Assert.IsAssignableFrom<IStatusCodeHttpResult>(cached).StatusCode);
        Assert.Equal(etag, repeat.Response.Headers.ETag.ToString());
    }

    [Fact]
    public async Task An_absent_mode_serves_the_site_default_and_an_unknown_mode_is_rejected()
    {
        await using var db = CreateDb();
        var tenant = AddTenant(db, "partner-one", "one.example.com", WhiteLabelStatus.Active);
        tenant.SetColorScheme(ColorSchemeMode.Dark, "Partner dark", Palette(), null, Now);
        await db.SaveChangesAsync();

        var implicitMode = await WhiteLabelEndpoints.GetColorSchemeCssAsync(
            "partner-one", null, new DefaultHttpContext(), db, CancellationToken.None);
        var missingMode = await WhiteLabelEndpoints.GetColorSchemeCssAsync(
            "partner-one", "LIGHT", new DefaultHttpContext(), db, CancellationToken.None);
        var unknownMode = await WhiteLabelEndpoints.GetColorSchemeCssAsync(
            "partner-one", "sepia", new DefaultHttpContext(), db, CancellationToken.None);

        Assert.Equal(ColorSchemeMode.Dark, WhiteLabelEndpoints.DefaultMode);
        Assert.Contains(":root[data-theme=\"dark\"]", Assert.IsType<ContentHttpResult>(implicitMode).ResponseContent!,
            StringComparison.Ordinal);
        Assert.Equal(404, Assert.IsAssignableFrom<IStatusCodeHttpResult>(missingMode).StatusCode);
        Assert.Equal("unknown_colorscheme_mode", ErrorCode(unknownMode));
    }

    [Fact]
    public async Task A_suspended_tenant_stops_serving_its_stylesheet()
    {
        await using var db = CreateDb();
        var tenant = AddTenant(db, "partner-one", "one.example.com", WhiteLabelStatus.Active);
        tenant.SetColorScheme(ColorSchemeMode.Dark, "Partner dark", Palette(), null, Now);
        tenant.Suspend(Now);
        await db.SaveChangesAsync();

        var result = await WhiteLabelEndpoints.GetColorSchemeCssAsync(
            "partner-one", "dark", new DefaultHttpContext(), db, CancellationToken.None);

        Assert.Equal(404, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
    }

    /// <summary>
    /// The stored value is re-checked on the way out, because a row can also be written by hand or by an older
    /// release, and this response is executed by the browser as a stylesheet.
    /// </summary>
    [Theory]
    [InlineData("{\"--track\":\"#fff; } body { display: none\"}")]
    [InlineData("{\"--track\":\"url(https://attacker.test/beacon)\"}")]
    [InlineData("{\"--track\":\"red\"}")]
    [InlineData("{\"--tr}ack\":\"#273034\"}")]
    [InlineData("[\"--track\"]")]
    [InlineData("not json at all")]
    public void A_hand_written_override_that_is_not_a_plain_colour_never_reaches_the_stylesheet(string storedJson) =>
        Assert.Empty(WhiteLabelEndpoints.SafeExtraTokens(storedJson));

    [Fact]
    public void A_safe_hand_written_override_still_reaches_the_stylesheet()
    {
        var emitted = WhiteLabelEndpoints.SafeExtraTokens(
            "{\"--track\":\"#273034\",\"--surface-mute\":\"rgb(255 255 255 / 2%)\",\"--bad\":\"red\"}").ToArray();

        Assert.Equal(
            new[] { ("--track", "#273034"), ("--surface-mute", "rgb(255 255 255 / 2%)") },
            emitted);
    }

    [Fact]
    public async Task The_admin_catalog_reports_the_full_palette_and_its_own_bound()
    {
        await using var db = CreateDb();
        var tenant = AddTenant(db, "partner-one", "one.example.com", WhiteLabelStatus.Active);
        tenant.SetColorScheme(ColorSchemeMode.Dark, "Partner dark", Palette(),
            "{\"--track\":\"#273034\"}", Now);
        AddTenant(db, "partner-draft", null, WhiteLabelStatus.Draft);
        await db.SaveChangesAsync();

        var catalog = await WhiteLabelEndpoints.LoadWhiteLabelsAsync(db, CancellationToken.None);

        Assert.Equal(2, catalog.Total);
        Assert.Equal(WhiteLabelEndpoints.MaximumListSize, catalog.Limit);
        Assert.Equal(["partner-draft", "partner-one"], catalog.Items.Select(item => item.Slug));
        var draft = catalog.Items[0];
        Assert.Equal(WhiteLabelStatus.Draft, draft.Status);
        Assert.Empty(draft.ColorSchemes);
        var scheme = Assert.Single(catalog.Items[1].ColorSchemes);
        Assert.Equal(ColorSchemeMode.Dark, scheme.Mode);
        Assert.Equal("#c9ff65", scheme.Palette.Accent);
        Assert.Equal("#080b0d", scheme.Palette.Background);
        Assert.Equal("#273034", Assert.Single(scheme.ExtraTokens!).Value);
        Assert.Equal("/api/whitelabels/partner-one/theme.css?mode=dark", scheme.CssUrl);
    }

    [Fact]
    public async Task The_admin_read_returns_one_tenant_in_any_status_in_the_catalog_shape()
    {
        await using var db = CreateDb();
        var draft = AddTenant(db, "partner-draft", null, WhiteLabelStatus.Draft);
        draft.SetColorScheme(ColorSchemeMode.Light, "Draft light", Palette(), null, Now);
        AddTenant(db, "partner-one", "one.example.com", WhiteLabelStatus.Active);
        await db.SaveChangesAsync();

        var found = await WhiteLabelEndpoints.GetAdminWhiteLabelAsync(draft.Id, db, CancellationToken.None);
        var missing = await WhiteLabelEndpoints.GetAdminWhiteLabelAsync(Guid.NewGuid(), db, CancellationToken.None);

        var body = Assert.IsType<AdminWhiteLabelResponse>(Assert.IsAssignableFrom<IValueHttpResult>(found).Value);
        var catalogRow = (await WhiteLabelEndpoints.LoadWhiteLabelsAsync(db, CancellationToken.None)).Items
            .Single(item => item.Id == draft.Id);
        Assert.Equal("partner-draft", body.Slug);
        Assert.Equal(WhiteLabelStatus.Draft, body.Status);
        Assert.Equal($"/white-labels/{draft.Id}", body.PreviewPath);
        Assert.Equal(ColorSchemeMode.Light, Assert.Single(body.ColorSchemes).Mode);
        Assert.Equal(JsonSerializer.Serialize(catalogRow, WireOptions), JsonSerializer.Serialize(body, WireOptions));
        Assert.Equal(404, Assert.IsAssignableFrom<IStatusCodeHttpResult>(missing).StatusCode);
    }

    [Fact]
    public async Task A_brand_switched_off_the_site_is_hidden_from_every_public_read_until_enabled()
    {
        await using var db = CreateDb();
        var active = AddTenant(db, "partner-one", "one.example.com", WhiteLabelStatus.Active);
        active.SetColorScheme(ColorSchemeMode.Dark, "Partner dark", Palette(), null, Now);
        var draft = AddTenant(db, "partner-draft", null, WhiteLabelStatus.Draft);
        await db.SaveChangesAsync();
        var http = new DefaultHttpContext();

        var disabled = await WhiteLabelEndpoints.DisableWhiteLabelAsync(active.Id, db, Clock, CancellationToken.None);
        var draftDisabled = await WhiteLabelEndpoints.DisableWhiteLabelAsync(draft.Id, db, Clock, CancellationToken.None);

        Assert.Equal(Now, Body(disabled).GetProperty("DisabledAt").GetDateTimeOffset());
        Assert.Equal(200, Assert.IsAssignableFrom<IStatusCodeHttpResult>(draftDisabled).StatusCode);
        Assert.Equal(404, StatusOf(await WhiteLabelEndpoints.GetWhiteLabelAsync("partner-one", db, CancellationToken.None)));
        Assert.Equal(404, StatusOf(await WhiteLabelEndpoints.GetColorSchemeCssAsync("partner-one", "dark", http, db, CancellationToken.None)));
        Assert.Equal(404, StatusOf(await WhiteLabelEndpoints.GetWhiteLabelPreviewAsync(active.Id, db, CancellationToken.None)));
        Assert.Equal(404, StatusOf(await WhiteLabelEndpoints.GetWhiteLabelPreviewAsync(draft.Id, db, CancellationToken.None)));
        // The operator still sees and can manage the brand, and its publication state is untouched.
        var adminRow = Assert.IsType<AdminWhiteLabelResponse>(Assert.IsAssignableFrom<IValueHttpResult>(
            await WhiteLabelEndpoints.GetAdminWhiteLabelAsync(active.Id, db, CancellationToken.None)).Value);
        Assert.Equal(Now, adminRow.DisabledAt);
        Assert.Equal(WhiteLabelStatus.Active, adminRow.Status);

        var enabled = await WhiteLabelEndpoints.EnableWhiteLabelAsync(active.Id, db, Clock, CancellationToken.None);
        var enabledAgain = await WhiteLabelEndpoints.EnableWhiteLabelAsync(active.Id, db, Clock, CancellationToken.None);

        Assert.Equal(JsonValueKind.Null, Body(enabled).GetProperty("DisabledAt").ValueKind);
        Assert.Equal(200, Assert.IsAssignableFrom<IStatusCodeHttpResult>(enabledAgain).StatusCode);
        Assert.Equal(200, StatusOf(await WhiteLabelEndpoints.GetWhiteLabelAsync("partner-one", db, CancellationToken.None)));
        Assert.Equal(200, StatusOf(await WhiteLabelEndpoints.GetWhiteLabelPreviewAsync(active.Id, db, CancellationToken.None)));
        Assert.Equal(404, StatusOf(await WhiteLabelEndpoints.GetWhiteLabelPreviewAsync(draft.Id, db, CancellationToken.None)));
    }

    [Fact]
    public async Task The_fallback_tenant_cannot_be_switched_off_and_an_unknown_brand_is_not_found()
    {
        await using var db = CreateDb();
        var fallback = AddTenant(db, "partner-one", "one.example.com", WhiteLabelStatus.Active);
        fallback.MarkDefault(Now);
        await db.SaveChangesAsync();

        var refused = await WhiteLabelEndpoints.DisableWhiteLabelAsync(fallback.Id, db, Clock, CancellationToken.None);
        var unknown = await WhiteLabelEndpoints.DisableWhiteLabelAsync(Guid.NewGuid(), db, Clock, CancellationToken.None);
        var unknownEnable = await WhiteLabelEndpoints.EnableWhiteLabelAsync(Guid.NewGuid(), db, Clock, CancellationToken.None);

        Assert.Equal(409, StatusOf(refused));
        Assert.Equal("whitelabel_default_cannot_be_disabled", ErrorCode(refused));
        Assert.Equal(404, StatusOf(unknown));
        Assert.Equal(404, StatusOf(unknownEnable));
        Assert.Null((await db.WhiteLabels.AsNoTracking().SingleAsync()).DisabledAt);
    }

    [Fact]
    public async Task An_admin_brand_upload_stores_a_content_version_and_leaves_the_brand_unchanged()
    {
        await using var db = CreateDb();
        var tenant = AddTenant(db, "partner-one", "one.example.com", WhiteLabelStatus.Active);
        tenant.SetBranding("/api/media/white-labels/old/logo.png", null, null, null, Now);
        await db.SaveChangesAsync();
        var storage = new RecordingMediaStorage();

        var dark = await MediaEndpoints.UploadWhiteLabelAdminMediaAsync(tenant.Id, "Logo-Dark", PngFile(), db, storage, CancellationToken.None);
        var retry = await MediaEndpoints.UploadWhiteLabelAdminMediaAsync(tenant.Id, "logo-dark", PngFile(), db, storage, CancellationToken.None);
        var changed = await MediaEndpoints.UploadWhiteLabelAdminMediaAsync(tenant.Id, "logo-dark", PngFile(0x01), db, storage, CancellationToken.None);
        var favicon = await MediaEndpoints.UploadWhiteLabelAdminMediaAsync(tenant.Id, "favicon", PngFile(), db, storage, CancellationToken.None);
        var unknownAsset = await MediaEndpoints.UploadWhiteLabelAdminMediaAsync(tenant.Id, "banner", PngFile(), db, storage, CancellationToken.None);
        var unknownTenant = await MediaEndpoints.UploadWhiteLabelAdminMediaAsync(Guid.NewGuid(), "logo", PngFile(), db, storage, CancellationToken.None);

        var darkUrl = Body(dark).GetProperty("mediaUrl").GetString()!;
        // The dark logo uses the legacy `logo` file name, so every API instance can serve it during a rollout.
        Assert.Equal($"/api/media/{MediaEndpoints.WhiteLabelMediaObjectName(tenant.Id, "logo", PngBytes(), "png")}", darkUrl);
        Assert.Equal(darkUrl, Body(retry).GetProperty("mediaUrl").GetString());
        Assert.NotEqual(darkUrl, Body(changed).GetProperty("mediaUrl").GetString());
        Assert.EndsWith("/favicon.png", Body(favicon).GetProperty("mediaUrl").GetString());
        Assert.Equal(4, storage.ObjectNames.Count);
        Assert.All(storage.ObjectNames, name =>
            Assert.True(PredictionMarket.Application.Media.MediaObjectNameValidator.TryValidate(name, out _), name));
        Assert.Equal(404, Assert.IsAssignableFrom<IStatusCodeHttpResult>(unknownAsset).StatusCode);
        Assert.Equal(404, Assert.IsAssignableFrom<IStatusCodeHttpResult>(unknownTenant).StatusCode);
        var stored = await db.WhiteLabels.AsNoTracking().SingleAsync();
        Assert.Equal("/api/media/white-labels/old/logo.png", stored.LogoUrl);
        Assert.Null(stored.LogoDarkUrl);
    }

    [Fact]
    public async Task An_unknown_numeric_mode_is_rejected_without_saving_a_palette()
    {
        await using var db = CreateDb();
        var tenant = AddTenant(db, "partner-one", null, WhiteLabelStatus.Draft);
        await db.SaveChangesAsync();
        var request = JsonSerializer.Deserialize<ColorSchemeRequest>(
            """{"Mode":123,"Name":"Invalid mode"}""", WireOptions)! with { Palette = Payload() };

        var result = await WhiteLabelEndpoints.SaveColorSchemeAsync(tenant.Id, request, db, Clock, CancellationToken.None);

        Assert.Equal(400, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal("unknown_colorscheme_mode", ErrorCode(result));
        Assert.Empty(await db.ColorSchemes.ToListAsync());
    }

    [Fact]
    public async Task An_unknown_numeric_status_cannot_silently_update_a_tenant()
    {
        await using var db = CreateDb();
        var tenant = AddTenant(db, "partner-one", null, WhiteLabelStatus.Draft);
        await db.SaveChangesAsync();

        var result = await WhiteLabelEndpoints.UpdateWhiteLabelAsync(tenant.Id,
            new WhiteLabelUpdateRequest("Changed", null, (WhiteLabelStatus)123, null, null, null, null, null),
            db, Clock, CancellationToken.None);

        Assert.Equal(400, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal("unknown_whitelabel_status", ErrorCode(result));
        db.ChangeTracker.Clear();
        Assert.Equal("partner-one", (await db.WhiteLabels.SingleAsync()).Name);
    }

    [Theory]
    [InlineData("--ACCENT", "--accent")]
    [InlineData(" --accent ", "--accent")]
    [InlineData("--K", "--k")]
    public async Task Colliding_normalized_overrides_are_rejected_without_replacing_the_palette(string first, string second)
    {
        await using var db = CreateDb();
        var tenant = AddTenant(db, "partner-one", null, WhiteLabelStatus.Draft);
        var (palette, _) = tenant.SetColorScheme(ColorSchemeMode.Dark, "Original", Palette(), null, Now);
        db.ColorSchemes.Add(palette);
        await db.SaveChangesAsync();

        var result = await WhiteLabelEndpoints.SaveColorSchemeAsync(tenant.Id,
            new ColorSchemeRequest(ColorSchemeMode.Dark, "Changed", Payload(),
                new Dictionary<string, string> { [first] = "#fff", [second] = "#000" }),
            db, Clock, CancellationToken.None);

        Assert.Equal(400, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal("colorscheme_token_invalid", ErrorCode(result));
        Assert.Equal(second, Body(result).GetProperty("token").GetString());
        db.ChangeTracker.Clear();
        var stored = await db.ColorSchemes.SingleAsync();
        Assert.Equal("Original", stored.Name);
        Assert.Null(stored.ExtraTokensJson);
    }

    [Fact]
    public async Task Suspending_a_hostless_draft_is_a_domain_rejection_before_persistence()
    {
        await using var db = CreateDb();
        var tenant = AddTenant(db, "partner-one", null, WhiteLabelStatus.Draft);
        await db.SaveChangesAsync();

        await Assert.ThrowsAsync<DomainException>(() => WhiteLabelEndpoints.UpdateWhiteLabelAsync(tenant.Id,
            new WhiteLabelUpdateRequest("Partner", null, WhiteLabelStatus.Suspended, null, null, null, null, null),
            db, Clock, CancellationToken.None));

        db.ChangeTracker.Clear();
        Assert.Equal(WhiteLabelStatus.Draft, (await db.WhiteLabels.SingleAsync()).Status);
    }

    // ---------------------------------------------------------------- helpers

    private static PredictionMarketDbContext CreateDb() => new(
        new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseInMemoryDatabase($"whitelabel-{Guid.NewGuid():N}").Options);

    private static WhiteLabel AddTenant(PredictionMarketDbContext db, string slug, string? host, WhiteLabelStatus status)
    {
        var tenant = WhiteLabel.Create(slug, slug, host, "ru", Now);
        if (status is WhiteLabelStatus.Active or WhiteLabelStatus.Suspended) tenant.Activate(Now);
        if (status == WhiteLabelStatus.Suspended) tenant.Suspend(Now);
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

    /// <summary>
    /// Mirrors the API's configured enum handling so a status or mode is inspected as the string the wire carries.
    /// Property names stay PascalCase here: these tests assert payload shape, and the framework applies camelCase.
    /// </summary>
    private static readonly JsonSerializerOptions WireOptions = new() { Converters = { new JsonStringEnumConverter() } };

    private static JsonElement Body(IResult result) =>
        JsonSerializer.SerializeToElement(Assert.IsAssignableFrom<IValueHttpResult>(result).Value, WireOptions);

    private static string? ErrorCode(IResult result) =>
        Body(result).TryGetProperty("error", out var error) ? error.GetString() : null;

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static int StatusOf(IResult result) => Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode ?? 200;

    private static byte[] PngBytes(byte trailer = 0x00) => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, trailer];

    private static FormFile PngFile(byte trailer = 0x00)
    {
        var content = new MemoryStream(PngBytes(trailer));
        return new FormFile(content, 0, content.Length, "file", "logo.png") { Headers = new HeaderDictionary(), ContentType = "image/png" };
    }

    private sealed class RecordingMediaStorage : PredictionMarket.Application.Abstractions.IMediaStorage
    {
        public List<string> ObjectNames { get; } = [];

        public Task PutAsync(string objectName, ReadOnlyMemory<byte> content, string contentType, CancellationToken cancellationToken = default)
        {
            ObjectNames.Add(objectName);
            return Task.CompletedTask;
        }

        public Task<PredictionMarket.Application.Abstractions.MediaBlob?> GetAsync(string objectName, CancellationToken cancellationToken = default) =>
            Task.FromResult<PredictionMarket.Application.Abstractions.MediaBlob?>(null);
    }
}
