using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Tests;

public sealed class CatalogHierarchyTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 18, 16, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("Sports", "sports")]
    [InlineData("Natural", "natural")]
    [InlineData("Forex и CFD", "forex-и-cfd")]
    [InlineData("  Weather  ", "weather")]
    public void A_category_slug_is_derived_from_the_display_title(string title, string slug)
    {
        Assert.Equal(slug, Category.SlugFromTitle(title));
        Assert.Equal(slug, Category.CreateFromTitle(title).Slug);
    }

    [Fact]
    public void A_title_that_cannot_form_a_slug_is_rejected()
    {
        Assert.Throws<DomainException>(() => Category.SlugFromTitle("!!!"));
    }

    [Fact]
    public void A_subcategory_belongs_to_one_category_and_can_be_created_from_a_title()
    {
        var category = Category.CreateFromTitle("Natural");
        var weather = Subcategory.CreateFromTitle(category.Id, "Weather");

        Assert.Equal(category.Id, weather.CategoryId);
        Assert.Equal("weather", weather.Slug);
        Assert.Equal("Weather", weather.Title);
        Assert.True(weather.IsActive);
    }

    [Fact]
    public void An_event_may_omit_a_subcategory()
    {
        var category = Category.CreateFromTitle("Sports");
        var predictionEvent = PredictionEvent.Create(category.Id, "mci-liv", "Manchester City vs Liverpool", null, Now);

        Assert.Equal(category.Id, predictionEvent.CategoryId);
        Assert.Null(predictionEvent.SubcategoryId);
    }

    [Fact]
    public void An_event_can_be_created_under_an_optional_subcategory()
    {
        var category = Category.CreateFromTitle("Natural");
        var weather = Subcategory.CreateFromTitle(category.Id, "Weather");
        var predictionEvent = PredictionEvent.Create(category.Id, "london-20260920", "Temperature in London — September 20", null, Now, weather.Id);

        Assert.Equal(category.Id, predictionEvent.CategoryId);
        Assert.Equal(weather.Id, predictionEvent.SubcategoryId);
    }
}
