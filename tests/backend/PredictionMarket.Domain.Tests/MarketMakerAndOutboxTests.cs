using System.Text.Json;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Domain.Trading;

namespace PredictionMarket.Domain.Tests;

public sealed class MarketMakerAndOutboxTests
{
    [Fact]
    public void Market_maker_is_launch_disabled_until_explicitly_enabled()
    {
        var now = DateTimeOffset.UtcNow;
        var config = MarketMakerConfig.Create(Guid.NewGuid(), Guid.NewGuid(), now);

        Assert.False(config.Enabled);
        Assert.False(config.KillSwitch);
        Assert.Equal(200, config.SpreadAtoms);
        Assert.Equal(3, config.Levels);
        Assert.Equal(100, config.LevelSpacingAtoms);
        Assert.Equal(10, config.QuoteSize);

        config.Update(true, config.SpreadAtoms, config.Levels, config.LevelSpacingAtoms, config.QuoteSize,
            config.MaxCashBudgetAtoms, config.MaxInventoryPerOutcome, now.AddMilliseconds(500));
        Assert.True(config.Enabled);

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
    public void Capital_proposal_allows_same_operator_confirmation_and_preserves_terminal_history()
    {
        var now = DateTimeOffset.UtcNow;
        var actor = Guid.NewGuid();
        var proposal = MarketMakerCapitalProposal.Create(Guid.NewGuid(), Guid.NewGuid(), actor, 0, "{}", now);

        proposal.Confirm(actor, now.AddSeconds(1));

        Assert.Equal(actor, proposal.ConfirmedBy);
        Assert.Equal(now.AddSeconds(1), proposal.ConfirmedAt);
        Assert.Throws<DomainException>(() => proposal.Confirm(actor, now.AddSeconds(2)));
        proposal.Cancel(now.AddSeconds(2));
        Assert.Null(proposal.CancelledAt);
        var cancelled = MarketMakerCapitalProposal.Create(Guid.NewGuid(), Guid.NewGuid(), actor, 0, "{}", now);
        cancelled.Cancel(now);
        Assert.Throws<DomainException>(() => cancelled.Confirm(actor, now.AddSeconds(1)));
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

    [Fact]
    public void Realtime_payload_serializer_uses_the_web_camel_case_contract_recursively()
    {
        var marketId = Guid.NewGuid();
        var occurredAt = new DateTimeOffset(2026, 8, 11, 10, 15, 0, TimeSpan.Zero);

        using var document = JsonDocument.Parse(RealtimePayloadJson.Serialize(new
        {
            MarketId = marketId,
            BookVersion = 42L,
            Status = MarketStatus.Resolving,
            OccurredAt = occurredAt,
            Resolution = new { WinningOutcomeId = (Guid?)null, PaidAtoms = 12_500L }
        }));
        var root = document.RootElement;

        Assert.Equal(["marketId", "bookVersion", "status", "occurredAt", "resolution"],
            root.EnumerateObject().Select(property => property.Name).ToArray());
        Assert.Equal(marketId, root.GetProperty("marketId").GetGuid());
        Assert.Equal(occurredAt, root.GetProperty("occurredAt").GetDateTimeOffset());
        Assert.Equal("Resolving", root.GetProperty("status").GetString());
        Assert.Equal(["winningOutcomeId", "paidAtoms"],
            root.GetProperty("resolution").EnumerateObject().Select(property => property.Name).ToArray());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("resolution").GetProperty("winningOutcomeId").ValueKind);
        Assert.False(root.TryGetProperty("MarketId", out _));
    }
}
