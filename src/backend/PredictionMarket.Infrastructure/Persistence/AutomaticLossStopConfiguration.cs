using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PredictionMarket.Domain.Trading;

namespace PredictionMarket.Infrastructure.Persistence;

internal sealed class AutomaticLossStopConfiguration : IEntityTypeConfiguration<AutomaticLossStop>
{
    public void Configure(EntityTypeBuilder<AutomaticLossStop> b)
    {
        b.ToTable("automatic_loss_stops");
        b.HasKey(x => x.ScopeKey);
        b.Property(x => x.StopId).HasDefaultValueSql("gen_random_uuid()");
        b.Property(x => x.ScopeKey).HasMaxLength(80);
        b.Property(x => x.Reason).HasMaxLength(100);
    }
}
