using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class PriceBoundaryConfigurationTests
{
    [Fact]
    public void Relational_model_enforces_launch_price_range_for_orders_and_fills()
    {
        using var db = new PredictionMarketDbContext(new DbContextOptionsBuilder<PredictionMarketDbContext>()
            .UseNpgsql("Host=localhost;Database=model_only;Username=model_only;Password=model_only")
            .Options);

        var model = db.GetService<IDesignTimeModel>().Model;
        var orderPrice = model.FindEntityType(typeof(Order))!.GetCheckConstraints()
            .Single(constraint => constraint.Name == "ck_orders_price");
        var fillPrice = model.FindEntityType(typeof(Fill))!.GetCheckConstraints()
            .Single(constraint => constraint.Name == "ck_fills_price");

        Assert.Equal("\"LimitPriceAtoms\" BETWEEN 100 AND 9900", orderPrice.Sql);
        Assert.Equal("\"PriceAtoms\" BETWEEN 100 AND 9900", fillPrice.Sql);
    }
}
