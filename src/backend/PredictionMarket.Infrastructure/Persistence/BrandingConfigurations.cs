using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PredictionMarket.Domain.Branding;
using PredictionMarket.Domain.Identity;

namespace PredictionMarket.Infrastructure.Persistence;

internal sealed class WhiteLabelConfiguration : IEntityTypeConfiguration<WhiteLabel>
{
    // A bare DNS name: at least two labels, each starting and ending alphanumeric. Kept in SQL as well as in the
    // domain because a tenant binding is also written by operators and fixtures, not only by the aggregate.
    private const string HostPattern =
        "'^[a-z0-9]([a-z0-9-]*[a-z0-9])?(\\.[a-z0-9]([a-z0-9-]*[a-z0-9])?)+$'";

    public void Configure(EntityTypeBuilder<WhiteLabel> b)
    {
        b.ToTable("whitelabels", t =>
        {
            t.HasCheckConstraint("ck_whitelabels_slug", "\"Slug\" ~ '^[a-z0-9][a-z0-9-]*[a-z0-9]$'");
            t.HasCheckConstraint("ck_whitelabels_host", "\"Host\" IS NULL OR \"Host\" ~ " + HostPattern);
            // Draft is the only state a tenant may occupy without a public binding; anything served needs a host.
            t.HasCheckConstraint("ck_whitelabels_serving_host", "\"Status\" = 'Draft' OR \"Host\" IS NOT NULL");
            // The fallback tenant is what an unmatched host renders, so it can never be a draft or suspended brand.
            t.HasCheckConstraint("ck_whitelabels_default_active", "NOT \"IsDefault\" OR \"Status\" = 'Active'");
            // A brand switched off the site cannot be what an unmatched host renders either.
            t.HasCheckConstraint("ck_whitelabels_default_enabled", "NOT \"IsDefault\" OR \"DisabledAt\" IS NULL");
            t.HasCheckConstraint("ck_whitelabels_locale", "\"DefaultLocale\" IN ('ru', 'en')");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Slug).HasMaxLength(WhiteLabel.MaximumSlugLength).IsRequired();
        b.Property(x => x.Name).HasMaxLength(WhiteLabel.MaximumNameLength).IsRequired();
        b.Property(x => x.Host).HasMaxLength(WhiteLabel.MaximumHostLength);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        b.Property(x => x.IsDefault).IsRequired();
        b.Property(x => x.DefaultLocale).HasMaxLength(2).HasDefaultValue("ru").IsRequired();
        b.Property(x => x.LogoUrl).HasMaxLength(WhiteLabel.MaximumUrlLength);
        b.Property(x => x.LogoDarkUrl).HasMaxLength(WhiteLabel.MaximumUrlLength);
        b.Property(x => x.FaviconUrl).HasMaxLength(WhiteLabel.MaximumUrlLength);
        b.Property(x => x.SupportEmail).HasMaxLength(WhiteLabel.MaximumEmailLength);
        b.Ignore(x => x.IsDisabled);

        b.HasIndex(x => x.Slug).IsUnique();
        b.HasIndex(x => x.OwnerUserId).HasFilter("\"OwnerUserId\" IS NOT NULL");
        b.HasIndex(x => x.Host).IsUnique().HasFilter("\"Host\" IS NOT NULL");
        // At most one fallback tenant exists at any time, enforced by the database rather than by a read-then-write.
        b.HasIndex(x => x.IsDefault).IsUnique().HasFilter("\"IsDefault\"");
        b.HasIndex(x => new { x.Status, x.Slug });

        // Restrict rather than cascade or set-null: a participant account is blocked, never deleted, and a brand an
        // operator may already have reviewed must not disappear or silently become ownerless.
        b.HasOne<User>().WithMany().HasForeignKey(x => x.OwnerUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.ColorSchemes).WithOne().HasForeignKey(x => x.WhiteLabelId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ColorSchemeConfiguration : IEntityTypeConfiguration<ColorScheme>
{
    private const string HexColorPattern = "'^#[0-9a-f]{6}$'";

    public void Configure(EntityTypeBuilder<ColorScheme> b)
    {
        b.ToTable("colorschemes", t =>
        {
            // Every token is stored ready to emit as a CSS custom property, so the shape is validated on write.
            t.HasCheckConstraint(
                "ck_colorschemes_tokens",
                string.Join(" AND ", ColorPalette.TokenNames.Select(token => "\"" + token + "\" ~ " + HexColorPattern)));
            t.HasCheckConstraint(
                "ck_colorschemes_extra_tokens",
                "\"ExtraTokensJson\" IS NULL OR jsonb_typeof(\"ExtraTokensJson\") = 'object'");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Mode).HasConversion<string>().HasMaxLength(10).IsRequired();
        b.Property(x => x.Name).HasMaxLength(ColorScheme.MaximumNameLength).IsRequired();
        foreach (var token in ColorPalette.TokenNames)
            b.Property<string>(token).HasMaxLength(ColorScheme.MaximumColorLength).IsRequired();
        b.Property(x => x.ExtraTokensJson).HasColumnType("jsonb");

        // One palette per theme mode per tenant: a second Dark scheme would make the served theme ambiguous.
        b.HasIndex(x => new { x.WhiteLabelId, x.Mode }).IsUnique();
    }
}
