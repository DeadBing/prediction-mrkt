using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Tests;

public sealed class EventMarketGroupingTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 13, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_new_event_is_a_plain_container_until_a_grouping_is_declared()
    {
        var predictionEvent = PredictionEvent.Create(Guid.NewGuid(), "econ-forexfactory-148387", "Release", null, Now);

        Assert.Equal(MarketGrouping.None, predictionEvent.Grouping);
        Assert.Null(predictionEvent.SeriesKey);
    }

    [Theory]
    [InlineData(MarketGrouping.None)]
    [InlineData(MarketGrouping.Independent)]
    [InlineData(MarketGrouping.MutuallyExclusive)]
    public void Grouping_and_series_are_stored_as_declared(MarketGrouping grouping)
    {
        var predictionEvent = PredictionEvent.Create(Guid.NewGuid(), "event-slug", "Event", null, Now);

        predictionEvent.ConfigureGrouping(grouping, "econ:forexfactory:US:cpi-y-y", Now.AddMinutes(1));

        Assert.Equal(grouping, predictionEvent.Grouping);
        Assert.Equal("econ:forexfactory:US:cpi-y-y", predictionEvent.SeriesKey);
        Assert.Equal(Now.AddMinutes(1), predictionEvent.UpdatedAt);
    }

    [Fact]
    public void An_empty_series_key_is_stored_as_absent_rather_than_as_blank_text()
    {
        var predictionEvent = PredictionEvent.Create(Guid.NewGuid(), "event-slug", "Event", null, Now);

        predictionEvent.ConfigureGrouping(MarketGrouping.Independent, "   ", Now);

        Assert.Null(predictionEvent.SeriesKey);
    }

    [Fact]
    public void A_series_key_longer_than_the_column_is_rejected()
    {
        var predictionEvent = PredictionEvent.Create(Guid.NewGuid(), "event-slug", "Event", null, Now);

        Assert.Throws<DomainException>(() => predictionEvent.ConfigureGrouping(MarketGrouping.Independent, new string('k', 201), Now));
    }

    [Fact]
    public void Editing_presentation_fields_never_resets_the_declared_grouping()
    {
        var predictionEvent = PredictionEvent.Create(Guid.NewGuid(), "event-slug", "Event", null, Now);
        predictionEvent.ConfigureGrouping(MarketGrouping.MutuallyExclusive, "econ:forexfactory:US:cpi-y-y", Now);

        predictionEvent.Update("Renamed", "New description", null, Now.AddHours(1), Now.AddHours(1));

        Assert.Equal(MarketGrouping.MutuallyExclusive, predictionEvent.Grouping);
        Assert.Equal("econ:forexfactory:US:cpi-y-y", predictionEvent.SeriesKey);
        Assert.Equal("Renamed", predictionEvent.Title);
    }
}
