using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using PredictionMarket.Domain.Branding;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class WhiteLabelConfigurationTests
{
    private const string BrandingMigration = "20260901111357_WhiteLabelBranding";

    private static PredictionMarketDbContext ModelOnlyContext() => new(
        new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseNpgsql("Host=localhost;Database=model_only;Username=model_only;Password=model_only")
            .Options);

    [Fact]
    public void The_branding_migration_is_registered()
    {
        using var db = ModelOnlyContext();

        Assert.Contains(BrandingMigration, db.Database.GetMigrations());
    }

    [Fact]
    public void White_labels_are_keyed_by_slug_and_bound_by_at_most_one_host()
    {
        using var db = ModelOnlyContext();
        var whiteLabel = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(WhiteLabel))!;

        Assert.Equal("whitelabels", whiteLabel.GetTableName());
        Assert.False(whiteLabel.FindProperty(nameof(WhiteLabel.Slug))!.IsNullable);
        Assert.True(whiteLabel.FindProperty(nameof(WhiteLabel.Host))!.IsNullable);
        Assert.Equal(WhiteLabel.MaximumSlugLength, whiteLabel.FindProperty(nameof(WhiteLabel.Slug))!.GetMaxLength());
        Assert.Equal(WhiteLabel.MaximumHostLength, whiteLabel.FindProperty(nameof(WhiteLabel.Host))!.GetMaxLength());

        var slug = SingleIndex(whiteLabel, nameof(WhiteLabel.Slug));
        Assert.True(slug.IsUnique);
        Assert.Null(slug.GetFilter());

        var host = SingleIndex(whiteLabel, nameof(WhiteLabel.Host));
        Assert.True(host.IsUnique);
        Assert.Equal("\"Host\" IS NOT NULL", host.GetFilter());
    }

    [Fact]
    public void At_most_one_white_label_can_be_the_fallback_tenant()
    {
        using var db = ModelOnlyContext();
        var whiteLabel = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(WhiteLabel))!;

        var isDefault = SingleIndex(whiteLabel, nameof(WhiteLabel.IsDefault));
        Assert.True(isDefault.IsUnique);
        Assert.Equal("\"IsDefault\"", isDefault.GetFilter());

        var activeOnly = Assert.Single(whiteLabel.GetCheckConstraints(),
            constraint => constraint.Name == "ck_whitelabels_default_active");
        Assert.Equal("NOT \"IsDefault\" OR \"Status\" = 'Active'", activeOnly.Sql);
        var enabledOnly = Assert.Single(whiteLabel.GetCheckConstraints(),
            constraint => constraint.Name == "ck_whitelabels_default_enabled");
        Assert.Equal("NOT \"IsDefault\" OR \"DisabledAt\" IS NULL", enabledOnly.Sql);
    }

    [Fact]
    public void The_site_switch_is_a_nullable_timestamp_so_existing_and_old_binary_rows_stay_shown()
    {
        using var db = ModelOnlyContext();
        var whiteLabel = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(WhiteLabel))!;

        var disabledAt = whiteLabel.FindProperty(nameof(WhiteLabel.DisabledAt))!;
        Assert.True(disabledAt.IsNullable);
        Assert.Null(disabledAt.GetDefaultValueSql());
        Assert.Null(whiteLabel.FindProperty(nameof(WhiteLabel.IsDisabled)));
    }

    [Fact]
    public void Only_a_draft_white_label_may_exist_without_a_host()
    {
        using var db = ModelOnlyContext();
        var whiteLabel = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(WhiteLabel))!;

        var servingHost = Assert.Single(whiteLabel.GetCheckConstraints(),
            constraint => constraint.Name == "ck_whitelabels_serving_host");
        Assert.Equal($"\"Status\" = 'Draft' OR \"Host\" IS NOT NULL OR \"Id\" = '{PredictionMarket.Domain.Branding.WhiteLabel.PlatformId}'", servingHost.Sql);
        Assert.Contains(whiteLabel.GetCheckConstraints(), constraint => constraint.Name == "ck_whitelabels_slug");
        Assert.Contains(whiteLabel.GetCheckConstraints(), constraint => constraint.Name == "ck_whitelabels_host");
        Assert.Contains(whiteLabel.GetCheckConstraints(), constraint => constraint.Name == "ck_whitelabels_locale");
    }

    [Fact]
    public void One_colour_scheme_per_mode_is_owned_by_its_white_label()
    {
        using var db = ModelOnlyContext();
        var scheme = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(ColorScheme))!;

        Assert.Equal("colorschemes", scheme.GetTableName());

        var modePerTenant = scheme.GetIndexes().Single(index => index.Properties.Select(property => property.Name)
            .SequenceEqual([nameof(ColorScheme.WhiteLabelId), nameof(ColorScheme.Mode)]));
        Assert.True(modePerTenant.IsUnique);

        var owner = Assert.Single(scheme.GetForeignKeys());
        Assert.Equal(typeof(WhiteLabel), owner.PrincipalEntityType.ClrType);
        Assert.Equal(DeleteBehavior.Cascade, owner.DeleteBehavior);
    }

    [Fact]
    public void Every_palette_token_is_a_required_hex_column_checked_in_sql()
    {
        using var db = ModelOnlyContext();
        var scheme = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(ColorScheme))!;

        var tokens = Assert.Single(scheme.GetCheckConstraints(), constraint => constraint.Name == "ck_colorschemes_tokens");
        foreach (var token in ColorPalette.TokenNames)
        {
            var property = scheme.FindProperty(token)!;
            Assert.False(property.IsNullable);
            Assert.Equal(ColorScheme.MaximumColorLength, property.GetMaxLength());
            Assert.Contains("\"" + token + "\" ~ '^#[0-9a-f]{6}$'", tokens.Sql, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Token_overrides_are_stored_as_an_optional_jsonb_object()
    {
        using var db = ModelOnlyContext();
        var scheme = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(ColorScheme))!;
        var overrides = scheme.FindProperty(nameof(ColorScheme.ExtraTokensJson))!;

        Assert.True(overrides.IsNullable);
        Assert.Equal("jsonb", overrides.GetColumnType());
        var objectOnly = Assert.Single(scheme.GetCheckConstraints(),
            constraint => constraint.Name == "ck_colorschemes_extra_tokens");
        Assert.Equal(
            "\"ExtraTokensJson\" IS NULL OR jsonb_typeof(\"ExtraTokensJson\") = 'object'",
            objectOnly.Sql);
    }

    private static IIndex SingleIndex(IEntityType entityType, string propertyName) =>
        entityType.GetIndexes().Single(index =>
            index.Properties.Select(property => property.Name).SequenceEqual([propertyName]));
}
