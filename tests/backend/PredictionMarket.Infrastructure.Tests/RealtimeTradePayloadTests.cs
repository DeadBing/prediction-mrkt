using System.Text.Json;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class RealtimeTradePayloadTests
{
    [Fact]
    public void Public_trade_event_contains_sequence_and_prices_but_no_account_or_order_ids()
    {
        var now = new DateTimeOffset(2026, 8, 10, 12, 0, 0, TimeSpan.Zero);
        var marketId = Guid.NewGuid();
        var outcomeId = Guid.NewGuid();
        var maker = Order.Create(Guid.NewGuid(), marketId, outcomeId, OrderSide.Sell,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4_200, 3, Guid.NewGuid(), 8, now);
        var taker = Order.Create(Guid.NewGuid(), marketId, outcomeId, OrderSide.Buy,
            OrderTimeInForce.ImmediateOrCancel, OrderSource.Quick, 4_500, 2, Guid.NewGuid(), 9, now);
        var fill = Fill.Create(maker, taker, 2, now);

        var message = EfOrderCommandService.CreateTradesOutboxMessage(marketId, 12, taker.BookSequence, [fill], now);

        Assert.Equal(OutboxAudience.PublicMarket, message.Audience);
        Assert.Equal("market.trades", message.Type);
        Assert.DoesNotContain("AccountId", message.PayloadJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("OrderId", message.PayloadJson, StringComparison.OrdinalIgnoreCase);
        using var payload = JsonDocument.Parse(message.PayloadJson);
        Assert.Equal(marketId, payload.RootElement.GetProperty("MarketId").GetGuid());
        Assert.Equal(12, payload.RootElement.GetProperty("BookVersion").GetInt64());
        var publicFill = Assert.Single(payload.RootElement.GetProperty("Fills").EnumerateArray());
        Assert.Equal(outcomeId, publicFill.GetProperty("OutcomeId").GetGuid());
        Assert.Equal(4_200, publicFill.GetProperty("PriceAtoms").GetInt32());
        Assert.Equal(2, publicFill.GetProperty("Quantity").GetInt64());
        Assert.Equal(9, publicFill.GetProperty("MatchSequence").GetInt64());
        Assert.Equal(0, publicFill.GetProperty("ExecutionIndex").GetInt32());
    }
}
