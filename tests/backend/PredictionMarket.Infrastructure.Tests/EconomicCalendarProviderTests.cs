using System.Net;
using System.Text;
using Microsoft.Extensions.Configuration;
using PredictionMarket.Application.Automation;
using PredictionMarket.Domain.Common;
using PredictionMarket.Infrastructure.Automation;

namespace PredictionMarket.Infrastructure.Tests;

public sealed class EconomicCalendarProviderTests
{
    private const string DayPayload = """
    {
      "limit": null,
      "offset": 0,
      "total": 3,
      "results": [
        {"ID":"151554","Time":"13/08/2026 02:00","Currency":"GBP","Event":"GDP m/m","Forecast":"0.0%","Actual":"0.3%","Previous":"0.0%","Impact":"high"},
        {"ID":"148387","Time":"13/08/2026 08:30","Currency":"USD","Event":"PPI m/m","Forecast":"0.2%","Actual":"n/a","Previous":"-0.3%","Impact":"high"},
        {"ID":"148765","Time":"13/08/2026 10:30","Currency":"USD","Event":"Natural Gas Storage","Forecast":"31B","Actual":"n/a","Previous":"33B","Impact":"low"}
      ]
    }
    """;

    private static readonly DateOnly CalendarDate = new(2026, 8, 13);

    [Fact]
    public void Builds_the_daily_route_the_scrapper_exposes()
    {
        Assert.Equal("api/forex/daily?day=13&month=8&year=2026", ForexFactoryCalendarProvider.BuildRelativeUrl(CalendarDate));
    }

    [Fact]
    public void Parses_a_day_payload_and_localises_new_york_wall_clock_to_utc()
    {
        var result = ForexFactoryCalendarProvider.ParseDay(DayPayload, CalendarDate);

        Assert.True(result.IsAvailable);
        var entries = result.Entries!;
        Assert.Equal(3, entries.Count);

        var ppi = entries.Single(entry => entry.ExternalId == "148387");
        Assert.Equal(new DateTimeOffset(2026, 8, 13, 12, 30, 0, TimeSpan.Zero), ppi.PublishTime);
        Assert.Equal("PPI m/m", ppi.EventName);
        Assert.Equal("USD", ppi.Currency);
        Assert.Equal("high", ppi.Impact);
        Assert.Equal("0.2%", ppi.ForecastRaw);
        Assert.Equal("-0.3%", ppi.PreviousRaw);
        Assert.Null(ppi.ActualRaw);

        var gdp = entries.Single(entry => entry.ExternalId == "151554");
        Assert.Equal(new DateTimeOffset(2026, 8, 13, 6, 0, 0, TimeSpan.Zero), gdp.PublishTime);
        Assert.Equal("0.3%", gdp.ActualRaw);
    }

    [Fact]
    public void Keeps_low_impact_rows_so_filtering_stays_a_single_documented_decision()
    {
        var result = ForexFactoryCalendarProvider.ParseDay(DayPayload, CalendarDate);

        Assert.Contains(result.Entries!, entry => entry.Impact == "low");
    }

    [Fact]
    public void Accepts_a_bare_array_payload()
    {
        var result = ForexFactoryCalendarProvider.ParseDay(
            """[{"ID":"1","Time":"13/08/2026 08:30","Currency":"USD","Event":"CPI y/y","Impact":"high","Forecast":"2.6%","Previous":"2.4%","Actual":"2.5%"}]""",
            CalendarDate);

        Assert.True(result.IsAvailable);
        Assert.Single(result.Entries!);
    }

    [Theory]
    [InlineData("""{"error":"Failed to fetch data"}""")]
    [InlineData("""{"total":1}""")]
    [InlineData("""{"results":{"ID":"1"}}""")]
    [InlineData("12")]
    public void An_unusable_envelope_is_retryable_rather_than_an_empty_day(string payload)
    {
        var result = ForexFactoryCalendarProvider.ParseDay(payload, CalendarDate);

        Assert.False(result.IsAvailable);
        Assert.NotNull(result.RetryableError);
    }

    [Fact]
    public void A_row_without_an_id_or_with_an_unreadable_time_is_dropped()
    {
        var result = ForexFactoryCalendarProvider.ParseDay("""
        {"results":[
          {"Time":"13/08/2026 08:30","Currency":"USD","Event":"No id","Impact":"high"},
          {"ID":"2","Time":"tomorrow","Currency":"USD","Event":"Bad time","Impact":"high"},
          {"ID":"3","Time":"08/03/2026 02:30","Currency":"USD","Event":"Nonexistent local time","Impact":"high"},
          {"ID":"4","Time":"13/08/2026 08:30","Currency":"USD","Event":"Fine","Impact":"high"}
        ]}
        """, CalendarDate);

        Assert.True(result.IsAvailable);
        Assert.Equal(["4"], result.Entries!.Select(entry => entry.ExternalId));
    }

    [Fact]
    public void Rows_outside_the_requested_new_york_day_are_dropped_at_both_local_boundaries()
    {
        var result = ForexFactoryCalendarProvider.ParseDay("""
        {"results":[
          {"ID":"previous","Time":"12/08/2026 23:59","Currency":"USD","Event":"Previous day","Impact":"high"},
          {"ID":"start","Time":"13/08/2026 00:00","Currency":"USD","Event":"Start boundary","Impact":"high"},
          {"ID":"end","Time":"13/08/2026 23:59","Currency":"USD","Event":"End boundary","Impact":"high"},
          {"ID":"next","Time":"14/08/2026 00:00","Currency":"USD","Event":"Next day","Impact":"high"}
        ]}
        """, CalendarDate);

        Assert.True(result.IsAvailable);
        var entries = result.Entries!;
        Assert.Equal(["start", "end"], entries.Select(entry => entry.ExternalId));
        Assert.Equal(2, result.UnreadableRows);
        Assert.Equal(new DateTimeOffset(2026, 8, 13, 4, 0, 0, TimeSpan.Zero), entries[0].PublishTime);
        // The final New York minute belongs to the requested day even though its UTC date is already August 14.
        Assert.Equal(new DateTimeOffset(2026, 8, 14, 3, 59, 0, TimeSpan.Zero), entries[1].PublishTime);
    }

    [Fact]
    public async Task A_daily_fetch_never_returns_a_row_from_a_neighbouring_provider_day()
    {
        const string payload = """
        {"results":[
          {"ID":"spill","Time":"14/08/2026 00:00","Currency":"USD","Event":"Spillover","Impact":"high"},
          {"ID":"today","Time":"13/08/2026 23:59","Currency":"USD","Event":"Today","Impact":"high"}
        ]}
        """;
        var provider = CreateProvider(HttpStatusCode.OK, payload, HttpStatusCode.OK, payload);

        var result = await provider.FetchDayAsync(CalendarDate);

        Assert.True(result.IsAvailable);
        Assert.Equal(["today"], result.Entries!.Select(entry => entry.ExternalId));
        Assert.Equal(1, result.UnreadableRows);
    }

    [Fact]
    public void An_out_of_day_duplicate_cannot_mask_the_valid_row_for_the_requested_day()
    {
        var result = ForexFactoryCalendarProvider.ParseDay("""
        {"results":[
          {"ID":"same","Time":"14/08/2026 00:00","Currency":"USD","Event":"Wrong day","Impact":"high"},
          {"ID":"same","Time":"13/08/2026 08:30","Currency":"USD","Event":"Right day","Impact":"high"}
        ]}
        """, CalendarDate);

        Assert.Single(result.Entries!);
        Assert.Equal("Right day", result.Entries![0].EventName);
    }

    [Fact]
    public void A_duplicated_id_inside_one_payload_is_only_read_once()
    {
        var result = ForexFactoryCalendarProvider.ParseDay("""
        {"results":[
          {"ID":"9","Time":"13/08/2026 08:30","Currency":"USD","Event":"First","Impact":"high"},
          {"ID":"9","Time":"13/08/2026 09:30","Currency":"USD","Event":"Second","Impact":"high"}
        ]}
        """, CalendarDate);

        Assert.Single(result.Entries!);
        Assert.Equal("First", result.Entries![0].EventName);
    }

    [Fact]
    public void Confirmations_that_agree_are_kept_and_a_disagreement_drops_the_entry()
    {
        var publish = new DateTimeOffset(2026, 8, 13, 12, 30, 0, TimeSpan.Zero);
        var agreed = new EconomicCalendarEntry("1", "PPI m/m", "USD", "high", publish, "0.2%", "-0.3%", "0.0%");
        var primary = new[]
        {
            agreed,
            new EconomicCalendarEntry("2", "CPI y/y", "USD", "high", publish, "2.6%", "2.4%", "2.5%"),
            new EconomicCalendarEntry("3", "Only primary", "USD", "high", publish, "1%", "1%", "1%")
        };
        var verification = new[]
        {
            agreed,
            // The same release read mid-revision: previous moved, so it must not be usable.
            new EconomicCalendarEntry("2", "CPI y/y", "USD", "high", publish, "2.6%", "2.3%", "2.5%")
        };

        var intersection = ForexFactoryCalendarProvider.Intersect(primary, verification);

        Assert.Equal(["1"], intersection.Select(entry => entry.ExternalId));
    }

    [Fact]
    public async Task A_retryable_status_never_yields_entries()
    {
        var provider = CreateProvider(HttpStatusCode.ServiceUnavailable, DayPayload, HttpStatusCode.OK, DayPayload);

        var single = await provider.FetchDayAsync(CalendarDate);
        var confirmed = await provider.FetchConfirmedDayAsync(CalendarDate);

        Assert.False(single.IsAvailable);
        Assert.Contains("retryable HTTP 503", single.RetryableError, StringComparison.Ordinal);
        Assert.False(confirmed.IsAvailable);
        Assert.Null(confirmed.Entries);
    }

    [Fact]
    public async Task A_successful_read_reports_the_absolute_source_url_of_each_confirmation()
    {
        var provider = CreateProvider(HttpStatusCode.OK, DayPayload, HttpStatusCode.OK, DayPayload);

        var confirmed = await provider.FetchConfirmedDayAsync(CalendarDate);

        Assert.True(confirmed.IsAvailable);
        Assert.Equal("http://primary.calendar.test/api/forex/daily?day=13&month=8&year=2026", confirmed.SourceUrl);
        Assert.Equal("http://verification.calendar.test/api/forex/daily?day=13&month=8&year=2026", confirmed.VerificationSourceUrl);
        Assert.Equal(3, confirmed.Entries!.Count);
    }

    [Fact]
    public async Task The_mock_provider_publishes_high_impact_releases_and_only_reveals_the_actual_after_publication()
    {
        var date = new DateOnly(2026, 8, 13);
        var beforePublication = new DateTimeOffset(2026, 8, 13, 0, 0, 0, TimeSpan.Zero);
        var afterPublication = new DateTimeOffset(2026, 8, 14, 0, 0, 0, TimeSpan.Zero);

        var before = await new MockEconomicCalendarProvider(new FixedClock(beforePublication)).FetchDayAsync(date);
        var after = await new MockEconomicCalendarProvider(new FixedClock(afterPublication)).FetchConfirmedDayAsync(date);

        Assert.All(before.Entries!, entry => Assert.Equal("high", entry.Impact));
        Assert.All(before.Entries!, entry => Assert.Null(entry.ActualRaw));
        Assert.All(after.Entries!, entry => Assert.NotNull(entry.ActualRaw));
        Assert.All(after.Entries!, entry => Assert.True(EconomicValueParser.TryParse(entry.ActualRaw, out _)));
        Assert.Equal(after.Entries!.Select(entry => entry.ExternalId), before.Entries!.Select(entry => entry.ExternalId));
    }

    [Fact]
    public void Settings_are_disabled_by_default_so_the_new_template_cannot_appear_mid_rollout()
    {
        var settings = EconomicCalendarSettings.Read(new ConfigurationBuilder().Build());

        Assert.False(settings.Enabled);
        Assert.Equal(TimeSpan.FromMinutes(5), settings.BettingCutoff);
        Assert.Equal(TimeSpan.FromMinutes(10), settings.StallAfter);
        Assert.Equal(TimeSpan.FromMinutes(15), settings.MinimumLead);
        Assert.Equal(28, settings.SyncHorizonDays);
        Assert.True(settings.Epsilon > 0m);
    }

    [Fact]
    public void Epsilon_can_be_overridden_per_event_type()
    {
        var settings = EconomicCalendarSettings.Read(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["EconomicCalendar:Epsilon"] = "0.001",
            ["EconomicCalendar:EpsilonOverrides:InflationCpiYoY"] = "0.05"
        }).Build());

        Assert.Equal(0.05m, settings.EpsilonFor(EconomicReleaseEventType.InflationCpiYoY));
        Assert.Equal(0.001m, settings.EpsilonFor(EconomicReleaseEventType.Other));
    }

    [Fact]
    public void A_negative_or_unreadable_epsilon_is_rejected_at_startup()
    {
        Assert.Throws<InvalidOperationException>(() => EconomicCalendarSettings.Read(
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["EconomicCalendar:Epsilon"] = "-1"
            }).Build()));
        Assert.Throws<InvalidOperationException>(() => EconomicCalendarSettings.Read(
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["EconomicCalendar:Epsilon"] = "loose"
            }).Build()));
    }

    [Theory]
    [InlineData("forexfactory", "forexfactory", ResolutionMethod.EconomicRelease)]
    [InlineData("mock", "mock", ResolutionMethod.MockEconomicRelease)]
    public void Provider_identity_selects_the_resolution_method(string marketProvider, string configured, ResolutionMethod expected)
    {
        Assert.Equal(expected, EfEconomicCalendarAutomationService.ValidateResolutionProviderIdentity(marketProvider, configured));
    }

    [Theory]
    [InlineData("mock", "forexfactory")]
    [InlineData("forexfactory", "mock")]
    [InlineData("binance", "binance")]
    [InlineData(null, "forexfactory")]
    public void Mock_evidence_is_never_accepted_for_a_live_market_and_the_reverse(string? marketProvider, string configured)
    {
        Assert.Throws<DomainException>(() =>
            EfEconomicCalendarAutomationService.ValidateResolutionProviderIdentity(marketProvider, configured));
    }

    private static ForexFactoryCalendarProvider CreateProvider(
        HttpStatusCode primaryStatus, string primaryBody, HttpStatusCode verificationStatus, string verificationBody) =>
        new(
            new HttpClient(new StubHandler(primaryStatus, primaryBody)) { BaseAddress = new Uri("http://primary.calendar.test/") },
            new HttpClient(new StubHandler(verificationStatus, verificationBody)) { BaseAddress = new Uri("http://verification.calendar.test/") });

    private sealed class StubHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
                RequestMessage = request
            });
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
