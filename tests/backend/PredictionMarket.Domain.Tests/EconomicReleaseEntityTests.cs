using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Tests;

public sealed class EconomicReleaseEntityTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 13, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Publish = new(2026, 8, 13, 12, 30, 0, TimeSpan.Zero);

    [Fact]
    public void A_new_release_is_discovered_and_has_no_market_group()
    {
        var release = Create();

        Assert.Equal(EconomicReleaseStatus.Discovered, release.Status);
        Assert.False(release.HasMarkets);
        Assert.Equal("forexfactory", release.Provider);
        Assert.Equal("USD", release.Currency);
        Assert.Equal(Publish, release.PublishTime);
    }

    [Fact]
    public void A_publish_time_that_is_not_utc_is_rejected()
    {
        Assert.Throws<DomainException>(() => EconomicRelease.Create("forexfactory", "148387", "PPI m/m",
            EconomicReleaseCountry.US, "USD", EconomicReleaseEventType.Other,
            new DateTimeOffset(2026, 8, 13, 8, 30, 0, TimeSpan.FromHours(-4)), Now));
    }

    [Fact]
    public void Values_and_schedule_stay_editable_until_the_market_group_exists()
    {
        var release = Create();

        release.ApplyCalendarReading("PPI m/m", EconomicReleaseEventType.Other, Publish.AddMinutes(30),
            "-0.2%", -0.2m, "-0.5%", -0.5m, Now);

        Assert.Equal(Publish.AddMinutes(30), release.PublishTime);
        Assert.Equal(-0.2m, release.ForecastValueNum);
        Assert.Equal(-0.5m, release.PreviousValueNum);
        Assert.Null(release.ProviderDriftNote);
    }

    [Fact]
    public void After_the_market_group_exists_a_revised_previous_value_is_recorded_but_never_applied()
    {
        var release = WithMarkets();

        release.ApplyCalendarReading("PPI m/m", EconomicReleaseEventType.Other, Publish, "-0.3%", -0.3m, "-0.1%", -0.1m, Now);

        Assert.Equal(-0.4m, release.PreviousValueNum);
        Assert.Equal("-0.4%", release.PreviousValueRaw);
        Assert.NotNull(release.ProviderDriftNote);
        Assert.Contains("previous value revised", release.ProviderDriftNote, StringComparison.Ordinal);
        Assert.Contains("frozen basis is unchanged", release.ProviderDriftNote, StringComparison.Ordinal);
        Assert.Null(release.LastError);
    }

    [Fact]
    public void After_the_market_group_exists_a_moved_publish_time_is_recorded_but_never_applied()
    {
        var release = WithMarkets();

        release.ApplyCalendarReading("PPI m/m", EconomicReleaseEventType.Other, Publish.AddHours(1),
            "-0.3%", -0.3m, "-0.4%", -0.4m, Now);

        Assert.Equal(Publish, release.PublishTime);
        Assert.Contains("publish time moved", release.ProviderDriftNote, StringComparison.Ordinal);
    }

    [Fact]
    public void A_market_group_requires_both_numeric_values()
    {
        var release = Create();
        release.ApplyCalendarReading("PPI m/m", EconomicReleaseEventType.Other, Publish, "n/a", null, "-0.4%", -0.4m, Now);

        Assert.Throws<DomainException>(() => release.AttachMarketGroup(Guid.NewGuid(), 0.05m, Now));
    }

    [Fact]
    public void A_release_can_only_receive_one_market_group()
    {
        var release = WithMarkets();

        Assert.Throws<DomainException>(() => release.AttachMarketGroup(Guid.NewGuid(), 0.05m, Now));
    }

    [Fact]
    public void Attaching_the_market_group_clears_the_skip_reason()
    {
        var release = Create();
        release.RecordSkipReason("Forecast value is missing or not numeric.", Now);
        release.ApplyCalendarReading("PPI m/m", EconomicReleaseEventType.Other, Publish, "-0.3%", -0.3m, "-0.4%", -0.4m, Now);

        release.AttachMarketGroup(Guid.NewGuid(), 0.05m, Now);

        Assert.Null(release.SkipReason);
        Assert.Equal(EconomicReleaseStatus.MarketsCreated, release.Status);
    }

    [Fact]
    public void A_release_without_markets_cannot_record_an_actual_value()
    {
        var release = Create();

        Assert.Throws<DomainException>(() => release.RecordActual("0.0%", 0m, "-0.1%", -0.1m, null, null, Publish));
    }

    [Fact]
    public void Recording_an_actual_keeps_the_frozen_previous_and_stores_the_observed_one_separately()
    {
        var release = WithMarkets();
        release.MarkAwaitingActual(Publish);

        release.RecordActual("0.0%", 0m, "-0.1%", -0.1m, "https://calendar.test/day", "https://calendar.test/day#verify", Publish);

        Assert.Equal(0m, release.ActualValueNum);
        Assert.Equal(-0.4m, release.PreviousValueNum);
        Assert.Equal(-0.1m, release.ObservedPreviousValueNum);
        Assert.Equal("-0.1%", release.ObservedPreviousValueRaw);
        Assert.Equal(Publish, release.ActualObservedAt);
    }

    [Fact]
    public void Resolution_requires_an_actual_value_and_is_terminal()
    {
        var release = WithMarkets();
        Assert.Throws<DomainException>(() => release.MarkResolved(EconomicReleaseDirection.Up, "{}", Publish));

        release.MarkAwaitingActual(Publish);
        release.RecordActual("0.0%", 0m, "-0.4%", -0.4m, null, null, Publish);
        release.MarkResolved(EconomicReleaseDirection.Up, "{\"direction\":\"Up\"}", Publish);

        Assert.Equal(EconomicReleaseStatus.Resolved, release.Status);
        Assert.Equal(EconomicReleaseDirection.Up, release.Result);
        Assert.Equal(0.05m, release.EpsilonUsed);
        Assert.Equal(Publish, release.ResolvedAt);

        release.MarkResolved(EconomicReleaseDirection.Down, "{\"direction\":\"Down\"}", Publish.AddHours(1));

        Assert.Equal(EconomicReleaseDirection.Up, release.Result);
        Assert.Equal(Publish, release.ResolvedAt);
    }

    [Fact]
    public void The_comparison_tolerance_is_frozen_together_with_the_traded_basis()
    {
        var release = Create();
        release.ApplyCalendarReading("PPI m/m", EconomicReleaseEventType.Other, Publish, "-0.3%", -0.3m, "-0.4%", -0.4m, Now);

        release.AttachMarketGroup(Guid.NewGuid(), 0.05m, Now);

        // Reading it from configuration at resolution time would let an operator change the published rules of a
        // market that is already trading.
        Assert.Equal(0.05m, release.EpsilonUsed);

        release.MarkAwaitingActual(Publish);
        release.RecordActual("-0.37%", -0.37m, "-0.4%", -0.4m, null, null, Publish);
        release.MarkResolved(EconomicReleaseDirection.Unchanged, "{}", Publish);

        Assert.Equal(0.05m, release.EpsilonUsed);
    }

    [Fact]
    public void A_negative_frozen_tolerance_is_rejected()
    {
        var release = Create();
        release.ApplyCalendarReading("PPI m/m", EconomicReleaseEventType.Other, Publish, "-0.3%", -0.3m, "-0.4%", -0.4m, Now);

        Assert.Throws<DomainException>(() => release.AttachMarketGroup(Guid.NewGuid(), -0.01m, Now));
    }

    [Fact]
    public void A_resolved_release_ignores_stall_and_retry_transitions()
    {
        var release = WithMarkets();
        release.MarkAwaitingActual(Publish);
        release.RecordActual("0.0%", 0m, "-0.4%", -0.4m, null, null, Publish);
        release.MarkResolved(EconomicReleaseDirection.Up, "{}", Publish);

        release.MarkStalled(Publish.AddMinutes(20));
        release.ScheduleRetry("late", Publish.AddMinutes(30), Publish.AddMinutes(20));

        Assert.Equal(EconomicReleaseStatus.Resolved, release.Status);
        Assert.Equal(0, release.Attempts);
        Assert.Null(release.LastError);
    }

    [Fact]
    public void Stalling_only_applies_to_a_release_that_is_waiting_for_its_actual_value()
    {
        var discovered = Create();
        discovered.MarkStalled(Publish.AddMinutes(20));
        Assert.Equal(EconomicReleaseStatus.Discovered, discovered.Status);

        var waiting = WithMarkets();
        waiting.MarkAwaitingActual(Publish);
        waiting.MarkStalled(Publish.AddMinutes(20));
        Assert.Equal(EconomicReleaseStatus.Stalled, waiting.Status);
    }

    [Fact]
    public void A_retry_error_never_overwrites_the_recorded_provider_drift()
    {
        var release = WithMarkets();
        release.ApplyCalendarReading("PPI m/m", EconomicReleaseEventType.Other, Publish, "-0.3%", -0.3m, "-0.1%", -0.1m, Now);
        var drift = release.ProviderDriftNote;

        release.ScheduleRetry("The confirmed actual value is missing or not numeric.", Publish.AddMinutes(1), Publish);

        Assert.Equal(drift, release.ProviderDriftNote);
        Assert.Equal("The confirmed actual value is missing or not numeric.", release.LastError);

        release.ClearRetry(Publish.AddMinutes(2));

        Assert.Equal(drift, release.ProviderDriftNote);
        Assert.Null(release.LastError);
    }

    [Fact]
    public void A_retry_must_be_scheduled_in_the_future_and_counts_an_attempt()
    {
        var release = WithMarkets();

        Assert.Throws<DomainException>(() => release.ScheduleRetry("boom", Publish, Publish));

        release.ScheduleRetry("boom", Publish.AddMinutes(1), Publish);

        Assert.Equal(1, release.Attempts);
        Assert.Equal(Publish.AddMinutes(1), release.NextAttemptAt);
        Assert.Equal("boom", release.LastError);

        release.ClearRetry(Publish.AddMinutes(2));

        Assert.Null(release.NextAttemptAt);
        Assert.Null(release.LastError);
        Assert.Equal(1, release.Attempts);
    }

    [Fact]
    public void An_external_id_with_unsupported_characters_is_rejected()
    {
        Assert.Throws<DomainException>(() => EconomicRelease.Create("forexfactory", "148 387/x", "PPI m/m",
            EconomicReleaseCountry.US, "USD", EconomicReleaseEventType.Other, Publish, Now));
    }

    [Fact]
    public void Sync_state_tracks_the_completed_weekly_epoch()
    {
        var epoch = new DateTimeOffset(2026, 8, 10, 5, 0, 0, TimeSpan.Zero);
        var state = EconomicCalendarSyncState.Create("ForexFactory", Now);

        Assert.Equal("forexfactory", state.Provider);
        Assert.False(state.IsEpochComplete(epoch));

        state.RecordFailure("provider down", Now);
        Assert.Equal(1, state.Attempts);
        Assert.False(state.IsEpochComplete(epoch));

        state.RecordSuccess(epoch, Now);
        Assert.True(state.IsEpochComplete(epoch));
        Assert.False(state.IsEpochComplete(epoch.AddDays(7)));
        Assert.Equal(0, state.Attempts);
        Assert.Null(state.LastError);
    }

    [Fact]
    public void An_economic_release_market_is_binary_and_needs_a_source_plus_resolution_boundary()
    {
        var closesAt = Publish.AddMinutes(-5);
        var market = Market.Create(Guid.NewGuid(), "econ-forexfactory-148387-increase", "Title", "Rules",
            MarketTemplate.EconomicRelease, Now, closesAt, Now);
        market.AddOutcome("yes", "Да", 6_000, 0);
        market.AddOutcome("no", "Нет", 4_000, 1);

        Assert.Throws<DomainException>(() => market.Open(Now));

        market.ConfigureEconomicRelease("forexfactory", "148387", Publish);
        market.Open(Now);

        Assert.Equal("forexfactory", market.SourceProvider);
        Assert.Equal("148387", market.SourceSymbol);
        Assert.Equal("release", market.SourceInterval);
        Assert.Equal(Publish, market.ExpectedResolutionAt);
        Assert.True(market.AcceptsOrdersAt(closesAt.AddSeconds(-1)));
        Assert.False(market.AcceptsOrdersAt(closesAt));
    }

    [Fact]
    public void An_economic_release_market_rejects_a_third_outcome_and_an_unknown_provider()
    {
        var market = Market.Create(Guid.NewGuid(), "econ-forexfactory-148387-increase", "Title", "Rules",
            MarketTemplate.EconomicRelease, Now, Publish.AddMinutes(-5), Now);
        market.AddOutcome("yes", "Да", 4_000, 0);
        market.AddOutcome("no", "Нет", 3_000, 1);
        market.AddOutcome("maybe", "Возможно", 3_000, 2);
        market.ConfigureEconomicRelease("forexfactory", "148387", Publish);

        Assert.Throws<DomainException>(() => market.Open(Now));
        Assert.Throws<DomainException>(() => Market.Create(Guid.NewGuid(), "econ-x", "Title", "Rules",
            MarketTemplate.EconomicRelease, Now, Publish.AddMinutes(-5), Now).ConfigureEconomicRelease("investing", "1", Publish));
    }

    [Fact]
    public void The_resolution_boundary_must_not_precede_the_close_boundary()
    {
        var market = Market.Create(Guid.NewGuid(), "econ-forexfactory-148387-increase", "Title", "Rules",
            MarketTemplate.EconomicRelease, Now, Publish.AddMinutes(-5), Now);

        Assert.Throws<DomainException>(() => market.ConfigureEconomicRelease("forexfactory", "148387", Publish.AddMinutes(-10)));
    }

    private static EconomicRelease Create() => EconomicRelease.Create("ForexFactory", "148387", "PPI m/m",
        EconomicReleaseCountry.US, "usd", EconomicReleaseEventType.Other, Publish, Now);

    private static EconomicRelease WithMarkets()
    {
        var release = Create();
        release.ApplyCalendarReading("PPI m/m", EconomicReleaseEventType.Other, Publish, "-0.3%", -0.3m, "-0.4%", -0.4m, Now);
        release.AttachMarketGroup(Guid.NewGuid(), 0.05m, Now);
        return release;
    }
}
