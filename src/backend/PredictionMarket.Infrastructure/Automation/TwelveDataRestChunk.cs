using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace PredictionMarket.Infrastructure.Automation;

// Scratch data for one independent REST observation. A completed observation consumes its generation's chunks.
internal sealed class TwelveDataRestChunk
{
    public required string Symbol { get; init; }
    public DateTimeOffset WindowStart { get; init; }
    public DateTimeOffset WindowEnd { get; init; }
    public Guid Generation { get; init; }
    public DateTimeOffset ChunkStart { get; init; }
    public required string Bars { get; init; }
}

internal sealed class TwelveDataRestChunkConfiguration : IEntityTypeConfiguration<TwelveDataRestChunk>
{
    public void Configure(EntityTypeBuilder<TwelveDataRestChunk> builder)
    {
        builder.ToTable("twelve_data_rest_chunks");
        builder.HasKey(row => new { row.Symbol, row.WindowStart, row.WindowEnd, row.Generation, row.ChunkStart });
        builder.Property(row => row.Symbol).HasMaxLength(32);
        builder.Property(row => row.Bars).HasColumnType("jsonb");
    }
}
