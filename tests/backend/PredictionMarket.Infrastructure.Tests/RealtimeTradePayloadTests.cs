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
        var secondMaker = Order.Create(Guid.NewGuid(), marketId, outcomeId, OrderSide.Sell,
            OrderTimeInForce.GoodTillCancelled, OrderSource.Limit, 4_300, 1, Guid.NewGuid(), 9, now);
        var taker = Order.Create(Guid.NewGuid(), marketId, outcomeId, OrderSide.Buy,
            OrderTimeInForce.ImmediateOrCancel, OrderSource.Quick, 4_500, 3, Guid.NewGuid(), 10, now);
        var fill = Fill.Create(maker, taker, 2, now);
        var secondFill = Fill.Create(secondMaker, taker, 1, now, 1);

        var message = EfOrderCommandService.CreateTradesOutboxMessage(marketId, 12, taker.BookSequence, [fill, secondFill], now);

        Assert.Equal(OutboxAudience.PublicMarket, message.Audience);
        Assert.Equal("market.trades", message.Type);
        Assert.DoesNotContain("AccountId", message.PayloadJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("OrderId", message.PayloadJson, StringComparison.OrdinalIgnoreCase);
        using var payload = JsonDocument.Parse(message.PayloadJson);
        Assert.False(payload.RootElement.TryGetProperty("MarketId", out _));
        Assert.False(payload.RootElement.TryGetProperty("Fills", out _));
        Assert.Equal(marketId, payload.RootElement.GetProperty("marketId").GetGuid());
        Assert.Equal(12, payload.RootElement.GetProperty("bookVersion").GetInt64());
        var publicFills = payload.RootElement.GetProperty("fills").EnumerateArray().ToArray();
        Assert.Equal(2, publicFills.Length);
        Assert.False(publicFills[0].TryGetProperty("Id", out _));
        Assert.Equal(fill.Id, publicFills[0].GetProperty("id").GetGuid());
        Assert.Equal(outcomeId, publicFills[0].GetProperty("outcomeId").GetGuid());
        Assert.Equal(4_200, publicFills[0].GetProperty("priceAtoms").GetInt32());
        Assert.Equal(2, publicFills[0].GetProperty("quantity").GetInt64());
        Assert.Equal(10, publicFills[0].GetProperty("matchSequence").GetInt64());
        Assert.Equal(0, publicFills[0].GetProperty("executionIndex").GetInt32());
        Assert.Equal(4_300, publicFills[1].GetProperty("priceAtoms").GetInt32());
        Assert.Equal(1, publicFills[1].GetProperty("executionIndex").GetInt32());
    }
}
