using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace PredictionMarket.Infrastructure.Persistence;

public sealed class PredictionMarketDbContextFactory : IDesignTimeDbContextFactory<PredictionMarketDbContext>
{
    public PredictionMarketDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
            ?? "Host=localhost;Port=5432;Database=prediction_market;Username=postgres;Password=postgres";
        var options = new DbContextOptionsBuilder<PredictionMarketDbContext>().UseNpgsql(connectionString).Options;
        return new PredictionMarketDbContext(options);
    }
}
