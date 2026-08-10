using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Domain.Trading;

namespace PredictionMarket.Domain.Tests;

public sealed class MarketMakerAndOutboxTests
{
    [Fact]
    public void Market_maker_defaults_are_conservative_and_kill_switch_is_explicit()
    {
        var now = DateTimeOffset.UtcNow;
        var config = MarketMakerConfig.Create(Guid.NewGuid(), Guid.NewGuid(), now);

        Assert.True(config.Enabled);
        Assert.False(config.KillSwitch);
        Assert.Equal(200, config.SpreadAtoms);
        Assert.Equal(3, config.Levels);
        Assert.Equal(100, config.LevelSpacingAtoms);
        Assert.Equal(10, config.QuoteSize);

        config.SetKillSwitch(true, now.AddSeconds(1));
        Assert.True(config.KillSwitch);
    }

    [Fact]
    public void Market_maker_state_versions_attempts_and_clears_errors_on_success()
    {
        var now = DateTimeOffset.UtcNow;
        var state = MarketMakerState.Create(Guid.NewGuid(), now);

        Assert.Equal(1, state.BeginRefresh(now.AddSeconds(1)));
        state.RecordError("invariant failed", now.AddSeconds(2));
        Assert.Equal(1, state.ConsecutiveErrors);
        state.RecordSuccess(42, now.AddSeconds(3));

        Assert.Equal(42, state.LastBookVersion);
        Assert.Equal(0, state.ConsecutiveErrors);
        Assert.Null(state.LastError);
    }

    [Fact]
    public void Outbox_factories_cannot_mix_public_and_private_targets()
    {
        var now = DateTimeOffset.UtcNow;
        var marketId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var market = OutboxMessage.CreateMarket("market.book-changed", marketId, "{}", now);
        var user = OutboxMessage.CreateUser("user.order-changed", userId, "{}", now);

        Assert.Equal(OutboxAudience.PublicMarket, market.Audience);
        Assert.Equal(marketId, market.MarketId);
        Assert.Null(market.UserId);
        Assert.Equal(OutboxAudience.PrivateUser, user.Audience);
        Assert.Equal(userId, user.UserId);
        Assert.Null(user.MarketId);
    }
}
