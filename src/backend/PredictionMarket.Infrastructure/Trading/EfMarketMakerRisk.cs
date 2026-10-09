using Microsoft.EntityFrameworkCore;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Infrastructure.Trading;

internal static class EfMarketMakerRisk
{
    // Caller holds the market lock for commands, or a repeatable-read snapshot for presentation.
    internal static async Task<MarketMakerRisk> ReadAsync(PredictionMarketDbContext db, MarketMakerCapital capital,
        long cashAtoms, CancellationToken ct)
    {
        var fees = await EfTradingFeeService.ProfileAsync(db, capital.MarketId, ct);
        var maximumRate = Math.Max(fees.TakerFeeRate, fees.MakerFeeRate);
        var quantities = await db.Outcomes.AsNoTracking().Where(x => x.MarketId == capital.MarketId)
            .Select(x => new { x.Id, Quantity = db.Positions.Where(p => p.AccountId == capital.AccountId && p.OutcomeId == x.Id)
                .Select(p => (long?)p.Quantity).FirstOrDefault() ?? 0 })
            .ToDictionaryAsync(x => x.Id, x => x.Quantity, ct);
        var orders = await db.Orders.AsNoTracking().Where(x => x.MarketId == capital.MarketId && x.AccountId == capital.AccountId &&
            (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled))
            .Select(x => new MarketMakerRiskOrder(x.OutcomeId, x.Side, x.LimitPriceAtoms, x.Quantity - x.FilledQuantity, maximumRate)).ToArrayAsync(ct);
        return MarketMakerRiskCalculator.Calculate(capital.FundedAtoms, checked(cashAtoms + capital.ReturnedAtoms), quantities, orders);
    }
}
