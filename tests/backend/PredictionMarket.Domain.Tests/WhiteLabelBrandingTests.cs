using PredictionMarket.Domain.Branding;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Tests;

public sealed class WhiteLabelBrandingTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 1, 12, 0, 0, TimeSpan.Zero);

    private static ColorPalette Palette() => new(
        Background: "#080B0D",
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

    [Fact]
    public void Creation_normalizes_the_tenant_identity_and_starts_unpublished()
    {
        var whiteLabel = WhiteLabel.Create("  Partner-One  ", "  Partner One  ", "  Brand.Example.COM. ", "EN", Now);

        Assert.Equal("partner-one", whiteLabel.Slug);
        Assert.Equal("Partner One", whiteLabel.Name);
        Assert.Equal("brand.example.com", whiteLabel.Host);
        Assert.Equal("en", whiteLabel.DefaultLocale);
        Assert.Equal(WhiteLabelStatus.Draft, whiteLabel.Status);
        Assert.False(whiteLabel.IsDefault);
        Assert.Empty(whiteLabel.ColorSchemes);
    }

    [Fact]
    public void A_draft_tenant_may_exist_without_a_host_but_cannot_be_activated()
    {
        var whiteLabel = WhiteLabel.Create("partner-one", "Partner One", null, "ru", Now);

        Assert.Null(whiteLabel.Host);
        Assert.Throws<DomainException>(() => whiteLabel.Activate(Now));
    }

    [Fact]
    public void Any_brand_can_be_switched_off_the_site_and_back_without_a_host()
    {
        var draft = WhiteLabel.Create("partner-one", "Partner One", null, "ru", Now);

        draft.Disable(Now.AddMinutes(1));
        draft.Disable(Now.AddMinutes(2));

        Assert.True(draft.IsDisabled);
        Assert.Equal(Now.AddMinutes(1), draft.DisabledAt);
        Assert.Equal(Now.AddMinutes(1), draft.UpdatedAt);
        Assert.Equal(WhiteLabelStatus.Draft, draft.Status);

        draft.Enable(Now.AddMinutes(3));
        draft.Enable(Now.AddMinutes(4));

        Assert.False(draft.IsDisabled);
        Assert.Null(draft.DisabledAt);
        Assert.Equal(Now.AddMinutes(3), draft.UpdatedAt);
    }

    [Fact]
    public void The_fallback_tenant_cannot_be_switched_off_and_a_switched_off_brand_cannot_become_it()
    {
        var fallback = WhiteLabel.Create("partner-one", "Partner One", "one.example.com", "ru", Now);
        fallback.Activate(Now);
        fallback.MarkDefault(Now);
        var hidden = WhiteLabel.Create("partner-two", "Partner Two", "two.example.com", "ru", Now);
        hidden.Activate(Now);
        hidden.Disable(Now);

        Assert.Throws<DomainException>(() => fallback.Disable(Now.AddMinutes(1)));
        Assert.Throws<DomainException>(() => hidden.MarkDefault(Now.AddMinutes(1)));
        Assert.False(fallback.IsDisabled);
        Assert.False(hidden.IsDefault);
    }

    [Fact]
    public void A_draft_without_a_host_cannot_be_suspended_or_partially_changed()
    {
        var tenant = WhiteLabel.Create("partner-one", "Partner One", null, "ru", Now);

        Assert.Throws<DomainException>(() => tenant.Suspend(Now.AddMinutes(1)));

        Assert.Equal(WhiteLabelStatus.Draft, tenant.Status);
        Assert.Null(tenant.Host);
        Assert.Equal(Now, tenant.UpdatedAt);
    }

    [Fact]
    public void An_unknown_mode_cannot_add_a_palette_or_change_the_tenant()
    {
        var tenant = WhiteLabel.Create("partner-one", "Partner One", null, "ru", Now);

        Assert.Throws<DomainException>(() => tenant.SetColorScheme(
            (ColorSchemeMode)123, "Unknown", Palette(), null, Now.AddMinutes(1)));

        Assert.Empty(tenant.ColorSchemes);
        Assert.Equal(Now, tenant.UpdatedAt);
    }

    [Fact]
    public void A_published_tenant_cannot_drop_its_host()
    {
        var whiteLabel = WhiteLabel.Create("partner-one", "Partner One", "brand.example.com", "ru", Now);
        whiteLabel.Activate(Now);

        Assert.Throws<DomainException>(() => whiteLabel.SetHost(null, Now));
        Assert.Equal("brand.example.com", whiteLabel.Host);
    }

    [Theory]
    [InlineData("https://brand.example.com")]
    [InlineData("brand.example.com/app")]
    [InlineData("brand.example.com:8080")]
    [InlineData("localhost")]
    [InlineData("-brand.example.com")]
    public void A_host_must_be_a_bare_domain_name(string host) =>
        Assert.Throws<DomainException>(() => WhiteLabel.NormalizeHost(host));

    [Theory]
    [InlineData("a")]
    [InlineData("-partner")]
    [InlineData("partner-")]
    [InlineData("partner one")]
    [InlineData("partner_one")]
    public void A_slug_must_be_a_hyphenated_lowercase_key(string slug) =>
        Assert.Throws<DomainException>(() => WhiteLabel.NormalizeSlug(slug));

    [Fact]
    public void Only_an_active_tenant_can_become_the_fallback_and_it_cannot_then_be_suspended()
    {
        var whiteLabel = WhiteLabel.Create("partner-one", "Partner One", "brand.example.com", "ru", Now);

        Assert.Throws<DomainException>(() => whiteLabel.MarkDefault(Now));

        whiteLabel.Activate(Now);
        whiteLabel.MarkDefault(Now);
        Assert.True(whiteLabel.IsDefault);
        Assert.Throws<DomainException>(() => whiteLabel.Suspend(Now));

        whiteLabel.ClearDefault(Now);
        whiteLabel.Suspend(Now);
        Assert.Equal(WhiteLabelStatus.Suspended, whiteLabel.Status);
    }

    [Fact]
    public void Branding_assets_normalize_blank_input_to_absent()
    {
        var whiteLabel = WhiteLabel.Create("partner-one", "Partner One", "brand.example.com", "ru", Now);
        whiteLabel.SetBranding("  https://cdn.example.com/logo.svg  ", "   ", null, " support@example.com ", Now);

        Assert.Equal("https://cdn.example.com/logo.svg", whiteLabel.LogoUrl);
        Assert.Null(whiteLabel.LogoDarkUrl);
        Assert.Null(whiteLabel.FaviconUrl);
        Assert.Equal("support@example.com", whiteLabel.SupportEmail);
        Assert.Throws<DomainException>(() => whiteLabel.SetBranding(null, null, null, "not-an-email", Now));
    }

    [Fact]
    public void A_palette_is_stored_as_lowercase_six_digit_hex()
    {
        var palette = Palette() with { Accent = "#ABC", TextPrimary = "#FFFFFF" };
        var whiteLabel = WhiteLabel.Create("partner-one", "Partner One", "brand.example.com", "ru", Now);

        var (scheme, created) = whiteLabel.SetColorScheme(ColorSchemeMode.Dark, "Partner dark", palette, null, Now);

        Assert.True(created);
        Assert.Equal("#aabbcc", scheme.Accent);
        Assert.Equal("#ffffff", scheme.TextPrimary);
        Assert.Equal("#080b0d", scheme.Background);
        Assert.Equal(ColorSchemeMode.Dark, scheme.Mode);
        Assert.Equal(whiteLabel.Id, scheme.WhiteLabelId);
        Assert.Null(scheme.ExtraTokensJson);
    }

    [Theory]
    [InlineData("")]
    [InlineData("c9ff65")]
    [InlineData("#c9ff6")]
    [InlineData("#c9ff65ff")]
    [InlineData("#g9ff65")]
    [InlineData("rgb(201 255 101)")]
    public void A_colour_token_must_be_a_hex_value(string value) =>
        Assert.Throws<DomainException>(() => ColorPalette.NormalizeColor(value, "Accent"));

    [Fact]
    public void One_tenant_holds_one_palette_per_mode_and_replaces_it_in_place()
    {
        var whiteLabel = WhiteLabel.Create("partner-one", "Partner One", "brand.example.com", "ru", Now);
        var (created, wasCreated) = whiteLabel.SetColorScheme(ColorSchemeMode.Dark, "Partner dark", Palette(), null, Now);
        var later = Now.AddHours(1);

        var (replaced, wasReplaced) = whiteLabel.SetColorScheme(
            ColorSchemeMode.Dark, "Partner dark v2", Palette() with { Accent = "#00ff00" }, "{\"--track\":\"#273034\"}", later);
        var (_, lightWasCreated) = whiteLabel.SetColorScheme(ColorSchemeMode.Light, "Partner light", Palette(), null, later);

        Assert.True(wasCreated);
        Assert.False(wasReplaced);
        Assert.True(lightWasCreated);
        Assert.Same(created, replaced);
        Assert.Equal(2, whiteLabel.ColorSchemes.Count);
        Assert.Single(whiteLabel.ColorSchemes, scheme => scheme.Mode == ColorSchemeMode.Dark);
        Assert.Equal("Partner dark v2", replaced.Name);
        Assert.Equal("#00ff00", replaced.Accent);
        Assert.Equal("{\"--track\":\"#273034\"}", replaced.ExtraTokensJson);
        Assert.Equal(Now, replaced.CreatedAt);
        Assert.Equal(later, replaced.UpdatedAt);
    }

    [Fact]
    public void Token_overrides_must_be_a_json_object()
    {
        var whiteLabel = WhiteLabel.Create("partner-one", "Partner One", "brand.example.com", "ru", Now);

        Assert.Throws<DomainException>(() =>
            whiteLabel.SetColorScheme(ColorSchemeMode.Dark, "Partner dark", Palette(), "[\"--track\"]", Now));
        Assert.Throws<DomainException>(() =>
            whiteLabel.SetColorScheme(ColorSchemeMode.Dark, "Partner dark", Palette(), "not json", Now));
        Assert.Empty(whiteLabel.ColorSchemes);
    }

    [Fact]
    public void A_palette_round_trips_through_the_stored_columns()
    {
        var whiteLabel = WhiteLabel.Create("partner-one", "Partner One", "brand.example.com", "ru", Now);
        var (scheme, _) = whiteLabel.SetColorScheme(ColorSchemeMode.Light, "Partner light", Palette(), null, Now);

        Assert.Equal(Palette().Normalize(), scheme.ToPalette());
        Assert.Equal(14, ColorPalette.TokenNames.Length);
    }
}
