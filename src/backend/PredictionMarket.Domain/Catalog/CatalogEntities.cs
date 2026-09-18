using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Catalog;

public sealed class Category
{
    private Category() { }
    private Category(string slug, string title) { Id = Guid.NewGuid(); Slug = Slugify(slug); Title = Required(title, 120); }

    public Guid Id { get; private set; }
    public string Slug { get; private set; } = string.Empty;
    public string Title { get; private set; } = string.Empty;
    public bool IsActive { get; private set; } = true;
    public int SortOrder { get; private set; }
    public static Category Create(string slug, string title) => new(slug, title);
    public static Category CreateFromTitle(string title) => new(SlugFromTitle(title), title);
    public void Update(string title, int sortOrder, bool isActive) { Title = Required(title, 120); SortOrder = sortOrder; IsActive = isActive; }

    /// <summary>
    /// Builds a catalog slug from a display title so an admin can create a category by name alone.
    /// Spaces become hyphens; anything that is not a letter, digit or hyphen is dropped.
    /// </summary>
    public static string SlugFromTitle(string title)
    {
        var words = (title ?? string.Empty).Trim().ToLowerInvariant()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var slug = string.Join("-", words.Select(word => new string(word.Where(character =>
            char.IsLetterOrDigit(character) || character == '-').ToArray())));
        while (slug.Contains("--", StringComparison.Ordinal)) slug = slug.Replace("--", "-", StringComparison.Ordinal);
        slug = slug.Trim('-');
        if (slug.Length > 100) slug = slug[..100].TrimEnd('-');
        return Slugify(slug);
    }

    public static string NormalizeSlug(string slug) => Slugify(slug);

    internal static string Slugify(string value)
    {
        var slug = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (slug.Length is < 1 or > 100 || slug.Any(c => !(char.IsLetterOrDigit(c) || c == '-'))) throw new DomainException("Slug is invalid.");
        return slug;
    }

    internal static string Required(string value, int max)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length == 0 || text.Length > max) throw new DomainException($"Text is required and must not exceed {max} characters.");
        return text;
    }
}

/// <summary>
/// Optional second catalog level under a <see cref="Category"/>. A category may have none, one, or many
/// subcategories; an event may omit this assignment and still belong to the parent category.
/// </summary>
public sealed class Subcategory
{
    private Subcategory() { }
    private Subcategory(Guid categoryId, string slug, string title)
    {
        Id = Guid.NewGuid();
        CategoryId = categoryId;
        Slug = Category.Slugify(slug);
        Title = Category.Required(title, 120);
    }

    public Guid Id { get; private set; }
    public Guid CategoryId { get; private set; }
    public string Slug { get; private set; } = string.Empty;
    public string Title { get; private set; } = string.Empty;
    public bool IsActive { get; private set; } = true;
    public int SortOrder { get; private set; }
    public static Subcategory Create(Guid categoryId, string slug, string title) => new(categoryId, slug, title);
    public static Subcategory CreateFromTitle(Guid categoryId, string title) => new(categoryId, Category.SlugFromTitle(title), title);
    public void Update(string title, int sortOrder, bool isActive)
    {
        Title = Category.Required(title, 120);
        SortOrder = sortOrder;
        IsActive = isActive;
    }
}

public sealed class PredictionEvent
{
    private PredictionEvent() { }
    private PredictionEvent(Guid categoryId, string slug, string title, string? description, DateTimeOffset now, Guid? subcategoryId)
    {
        Id = Guid.NewGuid(); CategoryId = categoryId; SubcategoryId = subcategoryId; Slug = Category.Slugify(slug); Title = Category.Required(title, 200);
        Description = description?.Trim(); CreatedAt = now; UpdatedAt = now;
    }

    public Guid Id { get; private set; }
    public Guid CategoryId { get; private set; }
    public Guid? SubcategoryId { get; private set; }
    public string Slug { get; private set; } = string.Empty;
    public string Title { get; private set; } = string.Empty;
    public string? Description { get; private set; }
    public string? ImageUrl { get; private set; }
    public DateTimeOffset? StartsAt { get; private set; }

    /// <summary>How this event's markets relate to each other. See <see cref="MarketGrouping"/>.</summary>
    public MarketGrouping Grouping { get; private set; } = MarketGrouping.None;

    /// <summary>
    /// The recurring family this event belongs to, such as one hourly symbol or one economic indicator. It is the
    /// only way to find sibling occurrences once every occurrence owns its own event.
    /// </summary>
    public string? SeriesKey { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public List<Market> Markets { get; private set; } = [];
    public static PredictionEvent Create(Guid categoryId, string slug, string title, string? description, DateTimeOffset now, Guid? subcategoryId = null) =>
        new(categoryId, slug, title, description, now, subcategoryId);

    /// <summary>
    /// Declares how the event's markets relate and which recurring family it belongs to. Kept separate from
    /// <see cref="Update"/> so editing presentation fields cannot silently reset the grouping semantics.
    /// </summary>
    public void ConfigureGrouping(MarketGrouping grouping, string? seriesKey, DateTimeOffset now)
    {
        var key = seriesKey?.Trim();
        if (key?.Length > 200) throw new DomainException("Event series key is too long.");
        Grouping = grouping;
        SeriesKey = string.IsNullOrEmpty(key) ? null : key;
        UpdatedAt = now;
    }
    public void Update(string title, string? description, string? imageUrl, DateTimeOffset? startsAt, DateTimeOffset now)
    {
        Title = Category.Required(title, 200); Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        if (imageUrl?.Length > 2048) throw new DomainException("Image URL is too long.");
        ImageUrl = string.IsNullOrWhiteSpace(imageUrl) ? null : imageUrl.Trim(); StartsAt = startsAt; UpdatedAt = now;
    }
}

public sealed class Market
{
    private Market() { }
    private Market(Guid eventId, string slug, string title, string rules, MarketTemplate template, DateTimeOffset opensAt,
        DateTimeOffset closesAt, DateTimeOffset now, DateTimeOffset? tradingClosesAt)
    {
        if (opensAt >= closesAt) throw new DomainException("Market open time must be before close time.");
        if (tradingClosesAt.HasValue && (tradingClosesAt.Value <= opensAt || tradingClosesAt.Value >= closesAt))
            throw new DomainException("Trading must close after the market opens and before the market closes.");
        Id = Guid.NewGuid(); EventId = eventId; Slug = Category.Slugify(slug); Title = Category.Required(title, 200);
        Rules = Category.Required(rules, 10_000); Template = template; OpensAt = opensAt; ClosesAt = closesAt;
        TradingClosesAt = tradingClosesAt; Status = MarketStatus.Draft; CreatedAt = now; UpdatedAt = now;
    }

    public Guid Id { get; private set; }
    public Guid EventId { get; private set; }
    public string Slug { get; private set; } = string.Empty;
    public string Title { get; private set; } = string.Empty;
    public string Rules { get; private set; } = string.Empty;
    public MarketTemplate Template { get; private set; }
    public MarketStatus Status { get; private set; }
    public int PayoutAtoms { get; private set; } = MarketConstants.PayoutAtoms;
    public DateTimeOffset OpensAt { get; private set; }
    public DateTimeOffset ClosesAt { get; private set; }
    public DateTimeOffset? TradingClosesAt { get; private set; }
    public DateTimeOffset? TradingEndedAt { get; private set; }
    public DateTimeOffset BettingClosesAt => TradingClosesAt ?? ClosesAt;
    public DateTimeOffset? ExpectedResolutionAt { get; private set; }
    public string? SourceProvider { get; private set; }
    public string? SourceSymbol { get; private set; }
    public string? SourceInterval { get; private set; }
    public decimal? StrikePrice { get; private set; }
    public long BookVersion { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public List<Outcome> Outcomes { get; private set; } = [];

    public static Market Create(Guid eventId, string slug, string title, string rules, MarketTemplate template, DateTimeOffset opensAt,
        DateTimeOffset closesAt, DateTimeOffset now, DateTimeOffset? tradingClosesAt = null) =>
        new(eventId, slug, title, rules, template, opensAt, closesAt, now, tradingClosesAt);

    public bool AcceptsOrdersAt(DateTimeOffset now) =>
        Status == MarketStatus.Open && now >= OpensAt && now < BettingClosesAt && TradingEndedAt is null;

    public Outcome AddOutcome(string slug, string title, int initialProbabilityBps, int sortOrder)
    {
        if (Status != MarketStatus.Draft) throw new DomainException("Outcomes can only be changed while the market is draft.");
        if (Outcomes.Count >= MarketConstants.MaxOutcomes) throw new DomainException("The market has reached the outcome limit.");
        if (Outcomes.Any(x => x.Slug == Category.Slugify(slug))) throw new DomainException("Outcome slug must be unique inside a market.");
        var outcome = Outcome.Create(Id, slug, title, initialProbabilityBps, sortOrder);
        Outcomes.Add(outcome);
        return outcome;
    }

    public void ConfigureBinance(string symbol, string interval, DateTimeOffset? expectedResolutionAt = null, decimal? strikePrice = null)
    {
        ConfigureHourlyPriceSource("binance", symbol, interval, expectedResolutionAt, strikePrice);
    }

    public void ConfigureMock(string symbol, string interval, DateTimeOffset? expectedResolutionAt = null, decimal? strikePrice = null)
    {
        ConfigureHourlyPriceSource("mock", symbol, interval, expectedResolutionAt, strikePrice);
    }

    public void ConfigureTwelveData(string symbol, string interval, DateTimeOffset? expectedResolutionAt = null, decimal? strikePrice = null)
    {
        ConfigureHourlyPriceSource("twelvedata", symbol, interval, expectedResolutionAt, strikePrice);
    }

    public void ConfigureEconomicRelease(string provider, string externalId, DateTimeOffset expectedResolutionAt)
    {
        if (Template != MarketTemplate.EconomicRelease || Status != MarketStatus.Draft)
            throw new DomainException("An economic-release source can only be configured for a draft economic-release market.");
        var normalizedProvider = Category.Required(provider, 40).ToLowerInvariant();
        if (normalizedProvider is not ("forexfactory" or "mock"))
            throw new DomainException("Economic-release source is not supported.");
        var normalizedExternalId = Category.Required(externalId, 32);
        if (expectedResolutionAt < ClosesAt) throw new DomainException("Expected resolution must be at or after market close.");
        SourceProvider = normalizedProvider;
        SourceSymbol = normalizedExternalId;
        SourceInterval = "release";
        ExpectedResolutionAt = expectedResolutionAt;
    }

    /// <summary>
    /// Binds one earthquake market to the country-month occurrence it observes. The observation window is the whole
    /// calendar month, so the resolution boundary is deliberately after <see cref="ClosesAt"/>: the provider is
    /// queried again for the complete period before anything pays out.
    /// </summary>
    public void ConfigureNaturalEarthquake(string provider, string occurrenceKey, DateTimeOffset expectedResolutionAt)
    {
        if (Template != MarketTemplate.NaturalEarthquake || Status != MarketStatus.Draft)
            throw new DomainException("An earthquake source can only be configured for a draft earthquake market.");
        ConfigureNaturalSource(provider, ["usgs", "mock"], occurrenceKey, "month", expectedResolutionAt);
    }

    /// <summary>Binds one temperature market to the city-day occurrence it observes.</summary>
    public void ConfigureNaturalWeather(string provider, string occurrenceKey, DateTimeOffset expectedResolutionAt)
    {
        if (Template != MarketTemplate.NaturalWeather || Status != MarketStatus.Draft)
            throw new DomainException("A weather source can only be configured for a draft weather market.");
        ConfigureNaturalSource(provider, ["openmeteo", "mock"], occurrenceKey, "day", expectedResolutionAt);
    }

    /// <summary>
    /// Binds one football match-winner variant to the Odds API fixture it observes. Betting ends at kickoff;
    /// resolution waits for a completed score after <paramref name="expectedResolutionAt"/>.
    /// </summary>
    public void ConfigureFootballMatch(string provider, string externalEventId, DateTimeOffset expectedResolutionAt)
    {
        if (Template != MarketTemplate.FootballMatch || Status != MarketStatus.Draft)
            throw new DomainException("A football source can only be configured for a draft football market.");
        var normalizedProvider = Category.Required(provider, 40).ToLowerInvariant();
        if (normalizedProvider is not ("oddsapi" or "mock"))
            throw new DomainException("Football-match source is not supported.");
        var normalizedExternalId = Category.Required(externalEventId, 32);
        if (normalizedExternalId.Any(character => !char.IsAsciiLetterOrDigit(character)))
            throw new DomainException("Football-match external id contains unsupported characters.");
        if (expectedResolutionAt < ClosesAt) throw new DomainException("Expected resolution must be at or after market close.");
        SourceProvider = normalizedProvider;
        SourceSymbol = normalizedExternalId;
        SourceInterval = "match";
        ExpectedResolutionAt = expectedResolutionAt;
    }

    private void ConfigureNaturalSource(string provider, string[] supportedProviders, string occurrenceKey, string interval,
        DateTimeOffset expectedResolutionAt)
    {
        var normalizedProvider = Category.Required(provider, 40).ToLowerInvariant();
        if (!supportedProviders.Contains(normalizedProvider)) throw new DomainException("Natural-market source is not supported.");
        var normalizedKey = Category.Required(occurrenceKey, 32);
        if (normalizedKey.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_')))
            throw new DomainException("Natural-market occurrence key contains unsupported characters.");
        if (expectedResolutionAt < ClosesAt) throw new DomainException("Expected resolution must be at or after market close.");
        SourceProvider = normalizedProvider;
        SourceSymbol = normalizedKey;
        SourceInterval = interval;
        ExpectedResolutionAt = expectedResolutionAt;
    }

    private void ConfigureHourlyPriceSource(string provider, string symbol, string interval, DateTimeOffset? expectedResolutionAt, decimal? strikePrice)
    {
        if (Template != MarketTemplate.PriceDirection || Status != MarketStatus.Draft)
            throw new DomainException("A price source can only be configured for a draft price-direction market.");
        var normalizedSymbol = Category.Required(symbol, 32).ToUpperInvariant();
        var normalizedInterval = Category.Required(interval, 32);
        if (provider == "binance" && (normalizedSymbol is not ("BTC-USDT" or "ETH-USDT") || normalizedInterval != "1h"))
            throw new DomainException("Binance price-direction markets support only BTC-USDT and ETH-USDT on 1h.");
        if (provider == "twelvedata" &&
            (normalizedSymbol is not ("EUR-USD" or "XAU-USD") ||
             normalizedInterval is not ("1h" or "1d" or "1mo" or "1y")))
            throw new DomainException("Twelve Data automation supports only EUR-USD and XAU-USD on the configured periods.");
        if (provider == "mock" && normalizedInterval is not ("1h" or "1d" or "1mo" or "1y"))
            throw new DomainException("Mock price-direction period is not supported.");
        if (provider is not ("binance" or "twelvedata" or "mock")) throw new DomainException("Price source is not supported.");
        if (strikePrice.HasValue && strikePrice.Value <= 0) throw new DomainException("Strike price must be positive.");
        SourceProvider = provider; SourceSymbol = normalizedSymbol; SourceInterval = normalizedInterval;
        StrikePrice = strikePrice;
        if (expectedResolutionAt.HasValue && expectedResolutionAt < ClosesAt) throw new DomainException("Expected resolution must be at or after market close.");
        ExpectedResolutionAt = expectedResolutionAt;
    }

    public void Schedule(DateTimeOffset now)
    {
        ValidateDefinition(); Status = MarketStatus.Scheduled; UpdatedAt = now;
    }

    public void Open(DateTimeOffset now)
    {
        if (Status is not (MarketStatus.Draft or MarketStatus.Scheduled)) throw new DomainException("Only a draft or scheduled market can open.");
        if (now < OpensAt || now >= ClosesAt) throw new DomainException("Market is outside its trading window.");
        ValidateDefinition(); Status = MarketStatus.Open; UpdatedAt = now;
    }

    public void BeginClosing(DateTimeOffset now) { if (Status is not (MarketStatus.Open or MarketStatus.Suspended)) throw new DomainException("Market is not tradeable."); EndTrading(now); Status = MarketStatus.Closing; UpdatedAt = now; }
    public void CompleteClosing(DateTimeOffset now) { if (Status != MarketStatus.Closing) throw new DomainException("Market is not closing."); EndTrading(now); Status = MarketStatus.Closed; UpdatedAt = now; }
    public void EndBetting(DateTimeOffset now)
    {
        if (Status is not (MarketStatus.Open or MarketStatus.Suspended)) throw new DomainException("Market is not tradeable.");
        if (!TradingEndedAt.HasValue)
        {
            var endedAt = now < BettingClosesAt ? now : BettingClosesAt;
            if (endedAt < OpensAt) endedAt = OpensAt;
            if (endedAt > ClosesAt) endedAt = ClosesAt;
            TradingEndedAt = endedAt;
        }
        UpdatedAt = now;
    }
    public void CloseUnopened(DateTimeOffset now)
    {
        if (Status is not (MarketStatus.Draft or MarketStatus.Scheduled) || now < ClosesAt) throw new DomainException("Only an expired unopened market can close.");
        ValidateDefinition(); EndTrading(now); Status = MarketStatus.Closed; UpdatedAt = now;
    }
    public void AbandonUnopened(DateTimeOffset now)
    {
        if (Status is not (MarketStatus.Draft or MarketStatus.Scheduled)) throw new DomainException("Only an unopened market can be abandoned.");
        EndTrading(now); Status = MarketStatus.Cancelled; UpdatedAt = now;
    }
    public void Suspend(DateTimeOffset now) { if (Status != MarketStatus.Open) throw new DomainException("Only an open market can be suspended."); Status = MarketStatus.Suspended; UpdatedAt = now; }
    public void Resume(DateTimeOffset now) { if (Status != MarketStatus.Suspended || now >= ClosesAt) throw new DomainException("Suspended market cannot resume."); Status = MarketStatus.Open; UpdatedAt = now; }
    public void BeginResolving(DateTimeOffset now) { if (Status != MarketStatus.Closed) throw new DomainException("Only a closed market can resolve."); EndTrading(now); Status = MarketStatus.Resolving; UpdatedAt = now; }
    public void BeginSettlement(DateTimeOffset now) { if (Status != MarketStatus.Resolving) throw new DomainException("Market is not resolving."); EndTrading(now); Status = MarketStatus.Settling; UpdatedAt = now; }
    public void MarkSettled(DateTimeOffset now) { if (Status != MarketStatus.Settling) throw new DomainException("Market is not settling."); EndTrading(now); Status = MarketStatus.Settled; UpdatedAt = now; }
    public void MarkCancelledAfterVoid(DateTimeOffset now) { if (Status != MarketStatus.Settling) throw new DomainException("Market is not settling."); EndTrading(now); Status = MarketStatus.Cancelled; UpdatedAt = now; }
    public void IncrementBookVersion(DateTimeOffset now) { BookVersion = checked(BookVersion + 1); UpdatedAt = now; }

    private void EndTrading(DateTimeOffset now)
    {
        if (TradingEndedAt.HasValue) return;
        var endedAt = now < OpensAt ? OpensAt : now < ClosesAt ? now : ClosesAt;
        TradingEndedAt = endedAt;
    }

    private void ValidateDefinition()
    {
        if (Outcomes.Count is < MarketConstants.MinOutcomes or > MarketConstants.MaxOutcomes) throw new DomainException("A market must have between 2 and 10 outcomes.");
        if (Outcomes.Sum(x => x.InitialProbabilityBps) != MarketConstants.ProbabilityBasisPoints) throw new DomainException("Initial probabilities must sum to 10,000 basis points.");
        if (Template is MarketTemplate.ManualBinary or MarketTemplate.PriceDirection or MarketTemplate.EconomicRelease
            or MarketTemplate.NaturalEarthquake or MarketTemplate.NaturalWeather or MarketTemplate.FootballMatch
            && Outcomes.Count != 2) throw new DomainException("Binary templates require exactly two outcomes.");
        if (Template == MarketTemplate.PriceDirection && (SourceProvider is null || SourceSymbol is null || SourceInterval is null)) throw new DomainException("Price-direction market requires a source definition.");
        if (Template == MarketTemplate.EconomicRelease && (SourceProvider is null || SourceSymbol is null || ExpectedResolutionAt is null)) throw new DomainException("Economic-release market requires a source definition and a resolution boundary.");
        if (Template is MarketTemplate.NaturalEarthquake or MarketTemplate.NaturalWeather &&
            (SourceProvider is null || SourceSymbol is null || SourceInterval is null || ExpectedResolutionAt is null))
            throw new DomainException("Natural market requires a source definition and a resolution boundary.");
        if (Template == MarketTemplate.FootballMatch &&
            (SourceProvider is null || SourceSymbol is null || SourceInterval is null || ExpectedResolutionAt is null))
            throw new DomainException("Football market requires a source definition and a resolution boundary.");
    }
}

public sealed class Outcome
{
    private Outcome() { }
    private Outcome(Guid marketId, string slug, string title, int probabilityBps, int sortOrder)
    {
        if (probabilityBps is <= 0 or >= MarketConstants.ProbabilityBasisPoints) throw new DomainException("Outcome probability must be between 1 and 9,999 bps.");
        Id = Guid.NewGuid(); MarketId = marketId; Slug = Category.Slugify(slug); Title = Category.Required(title, 120);
        InitialProbabilityBps = probabilityBps; SortOrder = sortOrder;
    }

    public Guid Id { get; private set; }
    public Guid MarketId { get; private set; }
    public string Slug { get; private set; } = string.Empty;
    public string Title { get; private set; } = string.Empty;
    public int InitialProbabilityBps { get; private set; }
    public int SortOrder { get; private set; }
    internal static Outcome Create(Guid marketId, string slug, string title, int probabilityBps, int sortOrder) => new(marketId, slug, title, probabilityBps, sortOrder);
}
