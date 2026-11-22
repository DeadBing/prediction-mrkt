using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace PredictionMarket.Infrastructure.Media;

public sealed class BrandMediaAsset
{
    public string ObjectName { get; private set; } = "";
    public DateTimeOffset? UnreferencedSince { get; private set; }
    public DateTimeOffset? PurgeStartedAt { get; private set; }
    public DateTimeOffset? PurgedAt { get; private set; }
}

internal sealed class BrandMediaConfiguration : IEntityTypeConfiguration<BrandMediaAsset>
{
    public void Configure(EntityTypeBuilder<BrandMediaAsset> b)
    {
        b.ToTable("brand_media_assets");
        b.HasKey(x => x.ObjectName);
        b.Property(x => x.ObjectName).HasMaxLength(256);
        b.HasIndex(x => x.UnreferencedSince).HasFilter("\"PurgedAt\" IS NULL");
    }
}
