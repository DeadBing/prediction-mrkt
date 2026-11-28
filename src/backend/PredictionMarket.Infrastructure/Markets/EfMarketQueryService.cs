using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Infrastructure.Markets;

internal sealed class EfMarketQueryService(PredictionMarketDbContext db, TimeProvider? timeProvider = null, IConfiguration? configuration = null) : IMarketQueryService
{
    private static readonly TimeSpan PriceChangeWindow = TimeSpan.FromHours(24);
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;

    public async Task<IReadOnlyList<MarketSummaryDto>> GetMarketsAsync(CancellationToken cancellationToken = default, Guid? whiteLabelId = null)
    {
        var discoverableStatuses = new[]
        {
            MarketStatus.Scheduled,
            MarketStatus.Open,
            MarketStatus.Suspended,
            MarketStatus.Closing
        };
        // Automatic Forex markets overlap for a day, month, and year. Keep every non-terminal
        // market discoverable even after newer hourly rows push it past the recent-page limit.
        var visible = db.Markets.AsNoTracking();
        if (whiteLabelId is { } brand)
        {
            var hidden = MarketCatalogVisibility.HiddenEventIds(db, brand);
            visible = visible.Where(x => !hidden.Contains(x.EventId));
        }
        var activeIds = await visible
            .Where(x => discoverableStatuses.Contains(x.Status))
            .OrderBy(x => x.ClosesAt)
            .ThenByDescending(x => x.CreatedAt)
            .Select(x => x.Id)
            .Take(500)
            .ToListAsync(cancellationToken);
        var pendingCapacity = Math.Max(0, 500 - activeIds.Count);
        var pendingIds = await visible
            .Where(x => x.Status == MarketStatus.Closed || x.Status == MarketStatus.Resolving ||
                        x.Status == MarketStatus.Settling)
            .OrderByDescending(x => x.ClosesAt)
            .ThenByDescending(x => x.CreatedAt)
            .Select(x => x.Id)
            .Take(pendingCapacity)
            .ToListAsync(cancellationToken);
        var terminalIds = await visible
            .Where(x => x.Status == MarketStatus.Settled || x.Status == MarketStatus.Cancelled)
            .OrderByDescending(x => x.CreatedAt)
            .Select(x => x.Id)
            .Take(100)
            .ToListAsync(cancellationToken);
        var ids = activeIds.Concat(pendingIds).Concat(terminalIds).Distinct().ToArray();
        return await BuildAsync(ids, cancellationToken);
    }

    public async Task<MarketSummaryDto?> GetMarketAsync(Guid marketId, CancellationToken cancellationToken = default)
    {
        var id = await db.Markets.AsNoTracking().Where(x => x.Id == marketId && x.Status != MarketStatus.Draft)
            .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(cancellationToken);
        return id.HasValue ? (await BuildAsync([id.Value], cancellationToken)).SingleOrDefault() : null;
    }

    public async Task<MarketSummaryDto?> GetMarketBySlugAsync(string slug, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(slug) || slug.Length > 100) return null;
        var ids = await db.Markets.AsNoTracking().Where(x => x.Slug == slug && x.Status != MarketStatus.Draft)
            .Select(x => x.Id).Take(2).ToListAsync(cancellationToken);
        return ids.Count == 1 ? (await BuildAsync(ids, cancellationToken)).SingleOrDefault() : null;
    }

    public async Task<EventSummaryDto?> GetEventAsync(Guid eventId, CancellationToken cancellationToken = default)
    {
        var predictionEvent = await db.Events.AsNoTracking()
            .Where(x => x.Id == eventId)
            .Select(x => new
            {
                x.Id, x.CategoryId, x.Slug, x.Title, x.Description, x.ImageUrl, x.StartsAt, x.Grouping, x.SeriesKey
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (predictionEvent is null) return null;

        // Ordered by the market window and then by slug so a grouped event lists its variants the same way every time.
        var marketIds = await db.Markets.AsNoTracking()
            .Where(x => x.EventId == eventId && x.Status != MarketStatus.Draft)
            .OrderBy(x => x.ClosesAt).ThenBy(x => x.Slug)
            .Select(x => x.Id)
            .ToListAsync(cancellationToken);
        var markets = await BuildAsync(marketIds, cancellationToken);
        return new EventSummaryDto(predictionEvent.Id, predictionEvent.CategoryId, predictionEvent.Slug,
            predictionEvent.Title, predictionEvent.Description, predictionEvent.ImageUrl, predictionEvent.StartsAt,
            predictionEvent.Grouping, predictionEvent.SeriesKey, markets);
    }

    private async Task<IReadOnlyList<MarketSummaryDto>> BuildAsync(IReadOnlyCollection<Guid> marketIds, CancellationToken cancellationToken)
    {
        if (marketIds.Count == 0) return [];
        // One read instant for every market in the response, so 24-hour volumes and price changes are mutually consistent.
        var readAt = _clock.GetUtcNow();
        var dayAgo = readAt - PriceChangeWindow;
        var markets = await db.Markets.AsNoTracking().Where(x => marketIds.Contains(x.Id) && x.Status != MarketStatus.Draft).ToListAsync(cancellationToken);
        var ids = markets.Select(x => x.Id).ToArray();
        var globalFee = await EfTradingFeeService.GlobalAsync(db, cancellationToken);
        var automaticProfiles = await db.AutomaticTradingProfiles.AsNoTracking().ToArrayAsync(cancellationToken);
        var automaticBaseline = await AutomaticMarketPolicy.ReadBaselineAsync(db, cancellationToken);
        var automaticStates = await db.AutomaticMarketStates.AsNoTracking().Where(x => ids.Contains(x.MarketId))
            .ToDictionaryAsync(x => x.MarketId, cancellationToken);
        var marketCategories = await (from market in db.Markets.AsNoTracking()
            join occurrence in db.Events.AsNoTracking() on market.EventId equals occurrence.Id
            where ids.Contains(market.Id) select new { market.Id, occurrence.CategoryId })
            .ToDictionaryAsync(x => x.Id, x => x.CategoryId, cancellationToken);
        var categoryFees = await (from market in db.Markets.AsNoTracking()
            join occurrence in db.Events.AsNoTracking() on market.EventId equals occurrence.Id
            join settings in db.TradingFeeCategorySettings.AsNoTracking() on occurrence.CategoryId equals settings.CategoryId
            join profile in db.TradingFeeProfiles.AsNoTracking() on settings.ProfileId equals profile.Id
            where ids.Contains(market.Id)
            select new { MarketId = market.Id, Profile = profile }).ToDictionaryAsync(x => x.MarketId, x => x.Profile, cancellationToken);
        var outcomes = await db.Outcomes.AsNoTracking().Where(x => ids.Contains(x.MarketId)).OrderBy(x => x.SortOrder).ToListAsync(cancellationToken);
        var outcomeIds = outcomes.Select(x => x.Id).ToArray();
        var orders = await (from x in db.Orders.AsNoTracking()
            join wallet in TradingEligibility.TradableWallets(db) on x.AccountId equals wallet.Id
            where ids.Contains(x.MarketId) && (x.Status == OrderStatus.Open || x.Status == OrderStatus.PartiallyFilled)
            select new { x.MarketId, x.OutcomeId, x.Source, x.Side, x.LimitPriceAtoms, Remaining = x.Quantity - x.FilledQuantity,
                Participant = x.Source != OrderSource.MarketMaker && wallet.Kind == WalletAccountKind.User && wallet.OwnerUserId.HasValue })
            .ToListAsync(cancellationToken);
        // "Participants" on the public UI means real users who submitted at least one accepted order,
        // including an order that is still resting. Counting fill account ids under-reported markets with
        // unmatched orders and could over-report a human-vs-system-MM trade as two people.
        var participantCounts = await (from participantOrder in db.Orders.AsNoTracking()
                                       join account in db.WalletAccounts.AsNoTracking()
                                           on participantOrder.AccountId equals account.Id
                                       where ids.Contains(participantOrder.MarketId) &&
                                             participantOrder.Status != OrderStatus.Rejected &&
                                             account.OwnerUserId.HasValue
                                       group account by participantOrder.MarketId into marketAccounts
                                       select new
                                       {
                                           MarketId = marketAccounts.Key,
                                           Count = marketAccounts.Select(account => account.OwnerUserId).Distinct().Count()
                                       })
            .ToDictionaryAsync(x => x.MarketId, x => x.Count, cancellationToken);
        var volumes = await db.Fills.AsNoTracking().Where(x => ids.Contains(x.MarketId))
            .GroupBy(x => x.MarketId).Select(g => new { MarketId = g.Key, Total = g.Sum(x => x.GrossAtoms),
                Day = g.Sum(x => x.CreatedAt > dayAgo && x.CreatedAt <= readAt ? x.GrossAtoms : 0L) })
            .ToDictionaryAsync(x => x.MarketId, cancellationToken);
        var latestFirst = db.Fills.AsNoTracking().OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.MatchSequence).ThenByDescending(x => x.ExecutionIndex).ThenByDescending(x => x.Id);
        var fills = await (from m in db.Markets.AsNoTracking() where ids.Contains(m.Id)
                           from f in latestFirst.Where(x => x.MarketId == m.Id).Take(20)
                           select new { f.Id, f.MarketId, f.OutcomeId, f.PriceAtoms, f.Quantity, f.CreatedAt, f.MatchSequence, f.ExecutionIndex })
            .ToListAsync(cancellationToken);
        var prices = await (from o in db.Outcomes.AsNoTracking()
                            join m in db.Markets on o.MarketId equals m.Id
                            where ids.Contains(m.Id)
                            let start = m.OpensAt > dayAgo ? m.OpensAt : dayAgo
                            select new { o.Id,
                                Last = latestFirst.Where(f => f.OutcomeId == o.Id).Select(f => (int?)f.PriceAtoms).FirstOrDefault(),
                                WindowLast = latestFirst.Where(f => f.OutcomeId == o.Id && f.CreatedAt > start && f.CreatedAt <= readAt)
                                    .Select(f => (int?)f.PriceAtoms).FirstOrDefault(),
                                Reference = latestFirst.Where(f => f.OutcomeId == o.Id && f.CreatedAt <= start)
                                    .Select(f => (int?)f.PriceAtoms).FirstOrDefault() }).ToDictionaryAsync(x => x.Id, cancellationToken);
        var resolutions = await db.MarketResolutions.AsNoTracking().Include(x => x.Payouts)
            .Where(x => ids.Contains(x.MarketId)).ToListAsync(cancellationToken);
        var corrections = await db.Set<ResolutionCorrection>().AsNoTracking().Include(x => x.Payouts)
            .Where(x => ids.Contains(x.MarketId) && x.Status == ResolutionCorrectionStatus.Confirmed)
            .OrderByDescending(x => x.RevisionNumber)
            .ToListAsync(cancellationToken);
        // Settlement shares a dispute across the linked variants of one release or fixture.
        // A detail request can contain just one market, so its siblings must be joined in the database.
        var unresolved = db.Set<MarketDispute>().AsNoTracking()
            .Where(d => d.Status == MarketDisputeStatus.PendingReview || d.Status == MarketDisputeStatus.Accepted);
        var blockedMarkets = unresolved.Where(d => ids.Contains(d.MarketId)).Select(d => new { d.MarketId, d.Status });
        if (markets.Any(m => m.Template == MarketTemplate.EconomicRelease))
            blockedMarkets = blockedMarkets.Concat(
                from target in db.EconomicReleaseMarkets where ids.Contains(target.MarketId)
                join sibling in db.EconomicReleaseMarkets on target.ReleaseId equals sibling.ReleaseId
                join dispute in unresolved on sibling.MarketId equals dispute.MarketId
                select new { target.MarketId, dispute.Status });
        if (markets.Any(m => m.Template == MarketTemplate.FootballMatch))
            blockedMarkets = blockedMarkets.Concat(
                from target in db.FootballMatchMarkets where ids.Contains(target.MarketId)
                join sibling in db.FootballMatchMarkets on target.MatchId equals sibling.MatchId
                join dispute in unresolved on sibling.MarketId equals dispute.MarketId
                select new { target.MarketId, dispute.Status });
        var blockingDisputes = (await blockedMarkets.Distinct().ToListAsync(cancellationToken)).ToLookup(x => x.MarketId, x => x.Status);
        var economicReleases = markets.Any(x => x.Template == MarketTemplate.EconomicRelease)
            ? await (from link in db.EconomicReleaseMarkets.AsNoTracking()
                     join release in db.EconomicReleases.AsNoTracking() on link.ReleaseId equals release.Id
                     where ids.Contains(link.MarketId)
                     select new EconomicReleaseProjection(link.MarketId, link.Variant, release.Country, release.EventName,
                         release.EventType, release.PublishTime, release.ForecastValueRaw, release.PreviousValueRaw,
                         release.ActualValueRaw, release.Result, release.EpsilonUsed))
                .ToDictionaryAsync(x => x.MarketId, cancellationToken)
            : [];
        var naturalEarthquakes = markets.Any(x => x.Template == MarketTemplate.NaturalEarthquake)
            ? await (from link in db.NaturalEarthquakeMarkets.AsNoTracking()
                     join occurrence in db.NaturalEarthquakeOccurrences.AsNoTracking() on link.OccurrenceId equals occurrence.Id
                     join country in db.NaturalEarthquakeCountries.AsNoTracking() on occurrence.CountryCode equals country.Code
                     where ids.Contains(link.MarketId)
                     select new NaturalEarthquakeProjection(link.MarketId, link.Kind, occurrence.CountryCode, country.NameEn,
                         country.NameRu, country.LocativePhraseRu, occurrence.PeriodStart, occurrence.PeriodEnd,
                         occurrence.CalculatedMagnitude,
                         occurrence.CalculatedCount, occurrence.MinimumMagnitude, occurrence.MagnitudeRawProbabilityBps,
                         occurrence.MagnitudeBaseProbabilityBps, occurrence.CountRawProbabilityBps,
                         occurrence.CountBaseProbabilityBps, occurrence.MagnitudeThresholdSource,
                         occurrence.CountThresholdSource, occurrence.HistoryMonths, occurrence.GeoVersion,
                         occurrence.MagnitudeConditionMetAt, occurrence.CountConditionMetAt,
                         occurrence.ObservedMaximumMagnitude, occurrence.ObservedCount, link.Result))
                .ToDictionaryAsync(x => x.MarketId, cancellationToken)
            : [];
        var footballMatches = markets.Any(x => x.Template == MarketTemplate.FootballMatch)
            ? await (from link in db.FootballMatchMarkets.AsNoTracking()
                     join match in db.FootballMatches.AsNoTracking() on link.MatchId equals match.Id
                     join league in db.FootballLeagues.AsNoTracking() on match.SportKey equals league.SportKey into leagues
                     from league in leagues.DefaultIfEmpty()
                     where ids.Contains(link.MarketId)
                     select new FootballMatchProjection(link.MarketId, link.Variant, match.SportKey,
                         league != null ? league.TitleEn : match.LeagueTitle,
                         league != null ? league.TitleRu : match.LeagueTitle,
                         match.HomeTeam, match.AwayTeam, match.CommenceTime, match.ExternalEventId,
                         match.ProbabilitySource ?? FootballProbabilitySource.Fallback, match.HomeScore, match.AwayScore,
                         match.Result))
                .ToDictionaryAsync(x => x.MarketId, cancellationToken)
            : [];
        var naturalWeather = markets.Any(x => x.Template == MarketTemplate.NaturalWeather)
            ? await (from link in db.NaturalWeatherMarkets.AsNoTracking()
                     join occurrence in db.NaturalWeatherOccurrences.AsNoTracking() on link.OccurrenceId equals occurrence.Id
                     join city in db.NaturalWeatherCities.AsNoTracking() on occurrence.CityCode equals city.Code
                     where ids.Contains(link.MarketId)
                     select new NaturalWeatherProjection(link.MarketId, link.Kind, occurrence.CityCode, city.CityNameEn,
                         city.CityNameRu, city.LocativePhraseRu, city.CountryCode, city.CountryNameEn, city.CountryNameRu,
                         occurrence.TargetDate, occurrence.TimeZoneId, occurrence.LocalDayStart, occurrence.LocalDayEnd,
                         occurrence.MaximumThresholdCelsius, occurrence.MinimumThresholdCelsius,
                         occurrence.ForecastMaximumCelsius, occurrence.ForecastMinimumCelsius,
                         occurrence.MaximumRawProbabilityBps, occurrence.MaximumBaseProbabilityBps,
                         occurrence.MinimumRawProbabilityBps, occurrence.MinimumBaseProbabilityBps,
                         occurrence.ProbabilitySource, occurrence.FallbackReason, occurrence.FallbackDetail,
                         occurrence.EnsembleMembers, occurrence.EnsembleModel, occurrence.ActualMaximumCelsius,
                         occurrence.ActualMinimumCelsius, link.Result))
                .ToDictionaryAsync(x => x.MarketId, cancellationToken)
            : [];
        var order = marketIds.Select((id, index) => (id, index)).ToDictionary(x => x.id, x => x.index);

        return markets.OrderBy(x => order[x.Id]).Select(market =>
        {
            var marketOutcomes = outcomes.Where(x => x.MarketId == market.Id).OrderBy(x => x.SortOrder).ToArray();
            var automatic = AutomaticMarketPolicy.Resolve(automaticBaseline, automaticProfiles, marketCategories.GetValueOrDefault(market.Id), market.Id);
            automatic = AutomaticMarketPolicy.ForOutcomeCount(automatic, marketOutcomes.Length);
            var marketOrders = orders.Where(x => x.MarketId == market.Id &&
                (x.Source == OrderSource.MarketMaker ? automatic.IncludesClassicQuotes : automatic.IncludesParticipantOrders)).ToArray();
            var marketFills = fills.Where(x => x.MarketId == market.Id).OrderByDescending(x => x.CreatedAt)
                .ThenByDescending(x => x.MatchSequence).ThenByDescending(x => x.ExecutionIndex).ThenByDescending(x => x.Id).ToArray();
            var changeSince = market.OpensAt > dayAgo ? market.OpensAt : dayAgo;
            var hasChangePeriod = changeSince < readAt;
            var books = marketOutcomes.Select(outcome =>
            {
                var outcomeOrders = marketOrders.Where(x => x.OutcomeId == outcome.Id).ToArray();
                var ticks = prices[outcome.Id];
                var directBestAsk = outcomeOrders.Where(x => x.Side == OrderSide.Sell).Select(x => (int?)x.LimitPriceAtoms).Min();
                int? impliedBestAsk = null;
                if (MarketConstants.SupportsParticipantMint(market.Template, marketOutcomes.Length))
                {
                    var oppositeBestParticipantBid = marketOrders
                        .Where(x => x.OutcomeId != outcome.Id && x.Side == OrderSide.Buy && x.Participant)
                        .Select(x => (int?)x.LimitPriceAtoms).Max();
                    if (oppositeBestParticipantBid.HasValue)
                        impliedBestAsk = MarketConstants.PayoutAtoms - oppositeBestParticipantBid.Value;
                }
                var executableBestAsk = directBestAsk.HasValue && impliedBestAsk.HasValue
                    ? Math.Min(directBestAsk.Value, impliedBestAsk.Value)
                    : directBestAsk ?? impliedBestAsk;
                // Price change counts trades only: a quote moving without a trade is not a change in the traded price.
                int? priceChange = null;
                if (hasChangePeriod && ticks.WindowLast is { } latest)
                {
                    var reference = ticks.Reference ?? outcome.InitialProbabilityBps * MarketConstants.PayoutAtoms / MarketConstants.ProbabilityBasisPoints;
                    priceChange = latest - reference;
                }
                return new OutcomeBookDto(outcome.Id, outcome.Slug, outcome.Title, outcome.SortOrder, outcome.InitialProbabilityBps,
                    outcomeOrders.Where(x => x.Side == OrderSide.Buy).Select(x => (int?)x.LimitPriceAtoms).Max(),
                    executableBestAsk,
                    ticks.Last,
                    priceChange);
            }).ToArray();
            var totals = volumes.GetValueOrDefault(market.Id);
            var volume = totals?.Total ?? 0;
            var volume24h = totals?.Day ?? 0;
            var traders = participantCounts.GetValueOrDefault(market.Id);
            var liquidity = marketOrders.Aggregate(0L, (total, resting) =>
                checked(total + checked(resting.Remaining * (long)resting.LimitPriceAtoms)));
            var recent = marketFills.Take(20).Select(fill => new RecentTradeDto(fill.Id, fill.OutcomeId, fill.PriceAtoms, fill.Quantity, fill.CreatedAt)).ToArray();
            var resolution = resolutions.SingleOrDefault(x => x.MarketId == market.Id);
            var correction = corrections.FirstOrDefault(x => x.MarketId == market.Id);
            var disputes = blockingDisputes[market.Id];
            var disputeStatus = disputes.Contains(MarketDisputeStatus.Accepted)
                ? MarketDisputeStatus.Accepted
                : disputes.Any()
                    ? MarketDisputeStatus.PendingReview
                    : (MarketDisputeStatus?)null;
            var outcomeSortOrders = marketOutcomes.ToDictionary(x => x.Id, x => x.SortOrder);
            var publicResolution = resolution is null ? null : new MarketResolutionDto(
                correction?.Id ?? resolution.Id,
                correction?.RevisionNumber ?? 1,
                correction?.Kind,
                correction?.Method ?? resolution.Method,
                resolution.Status,
                correction is null ? resolution.WinningOutcomeId : correction.WinningOutcomeId,
                (correction is null
                    ? resolution.Payouts.Select(x => new ResolutionPayoutDto(x.OutcomeId, x.PayoutAtoms))
                    : correction.Payouts.Select(x => new ResolutionPayoutDto(x.OutcomeId, x.PayoutAtoms)))
                    .OrderBy(payout => outcomeSortOrders.GetValueOrDefault(payout.OutcomeId, int.MaxValue))
                    .ThenBy(payout => payout.OutcomeId)
                    .ToArray(),
                FootballEvidenceRedaction.Json(correction?.EvidenceJson ?? resolution.EvidenceJson),
                correction is null && resolution.Method == ResolutionMethod.EconomicRelease
                    ? FootballEvidenceRedaction.Text(EconomicCalendarClock.PublicEvidenceUrl(resolution.SourceUrl, market.SourceSymbol))
                    : FootballEvidenceRedaction.Text(correction is null ? resolution.SourceUrl : correction.SourceUrl),
                correction?.ProposedAt ?? resolution.ProposedAt,
                correction?.ConfirmedAt ?? resolution.ConfirmedAt,
                disputeStatus,
                correction?.CompensationAtoms ?? 0,
                correction?.CompensatedAt);
            economicReleases.TryGetValue(market.Id, out var projection);
            var reviewedActual = projection is null ? null : ReviewedEconomicActual.FromCorrection(correction?.EvidenceJson, projection.ActualValueRaw);
            var economicRelease = projection is not null &&
                                  projection.ForecastValueRaw is not null && projection.PreviousValueRaw is not null &&
                                  projection.Epsilon is { } frozenEpsilon
                ? new EconomicReleaseMarketDto(projection.Variant, projection.Country, projection.EventName,
                    projection.EventType, projection.PublishTime, projection.ForecastValueRaw, projection.PreviousValueRaw,
                    reviewedActual?.Raw ?? projection.ActualValueRaw, reviewedActual?.Direction ?? projection.Result, frozenEpsilon)
                : null;
            var earthquake = naturalEarthquakes.TryGetValue(market.Id, out var earthquakeProjection)
                ? earthquakeProjection.ToDto()
                : null;
            var weather = naturalWeather.TryGetValue(market.Id, out var weatherProjection)
                ? weatherProjection.ToDto()
                : null;
            var football = footballMatches.TryGetValue(market.Id, out var footballProjection)
                ? footballProjection.ToDto()
                : null;
            SmartMmQuoteDto? smartQuote = null;
            if (configuration?.GetValue<bool>("AutomaticMarketMaking:Enabled") == true && automatic.Options.TradingMode == "Automatic" &&
                automatic.Options.AutomaticEnabled && automaticStates.TryGetValue(market.Id, out var state))
            {
                var yesPrice = (int)Math.Round(10000 * LmsrQuoteEngine.YesProbability(state.B,
                    state.InitialYesPriceBps, state.NetYesContracts, state.NetNoContracts));
                smartQuote = new(state.YesOutcomeId, state.NoOutcomeId, yesPrice, 10000 - yesPrice, state.UpdatedAt);
            }
            var feeProfile = automatic.IsConfigured && automatic.Options.TradingMode != "ClassicMm"
                ? TradingFeeProfile.ForExecutedNotional(market.Id, automatic.Revision,
                    automatic.Options.FeeEnabled ? automatic.Options.TradingFeeRate : 0)
                : categoryFees.GetValueOrDefault(market.Id) ?? globalFee;
            return new MarketSummaryDto(market.Id, market.EventId, market.Slug, market.Title, market.Rules, market.Template,
                market.Status, market.OpensAt, market.ClosesAt, market.TradingClosesAt, market.ExpectedResolutionAt, market.SourceProvider,
                market.SourceSymbol, market.SourceInterval, market.StrikePrice, market.BookVersion, books, volume, traders, liquidity, recent,
                publicResolution, economicRelease, earthquake, weather, football,
                EfTradingFeeService.ToDto(feeProfile), automatic.Options.TradingMode,
                automatic.Options.TradingMode == "ClassicMm" ? 100 : automatic.Options.MinimumOrderAtoms,
                automatic.Options.TradingMode == "ClassicMm" ? MarketConstants.MaxUserOrderNotionalAtoms : automatic.Options.MaximumOrderAtoms,
                automatic.Options.TradingMode == "ClassicMm" ? 1 : automatic.Options.PriceTickAtoms, smartQuote,
                volume24h, hasChangePeriod ? changeSince : null, market.TradingEndedAt);
        }).ToArray();
    }

    private sealed record EconomicReleaseProjection(
        Guid MarketId,
        EconomicReleaseVariant Variant,
        EconomicReleaseCountry Country,
        string EventName,
        EconomicReleaseEventType EventType,
        DateTimeOffset PublishTime,
        string? ForecastValueRaw,
        string? PreviousValueRaw,
        string? ActualValueRaw,
        EconomicReleaseDirection? Result,
        decimal? Epsilon);

    private sealed record NaturalEarthquakeProjection(
        Guid MarketId,
        NaturalEarthquakeMarketKind Kind,
        string CountryCode,
        string CountryNameEn,
        string CountryNameRu,
        string CountryLocativeRu,
        DateTimeOffset PeriodStart,
        DateTimeOffset PeriodEnd,
        int CalculatedMagnitude,
        int CalculatedCount,
        decimal MinimumMagnitude,
        int MagnitudeRawProbabilityBps,
        int MagnitudeBaseProbabilityBps,
        int CountRawProbabilityBps,
        int CountBaseProbabilityBps,
        NaturalThresholdSource MagnitudeThresholdSource,
        NaturalThresholdSource CountThresholdSource,
        int HistoryMonths,
        string GeoVersion,
        DateTimeOffset? MagnitudeConditionMetAt,
        DateTimeOffset? CountConditionMetAt,
        decimal? ObservedMaximumMagnitude,
        int? ObservedCount,
        bool? Result)
    {
        /// <summary>Projects only the facts belonging to this market's own question.</summary>
        public NaturalEarthquakeMarketDto ToDto()
        {
            var isMagnitude = Kind == NaturalEarthquakeMarketKind.MaximumMagnitude;
            return new NaturalEarthquakeMarketDto(Kind, CountryCode, CountryNameEn, CountryNameRu, CountryLocativeRu,
                PeriodStart, PeriodEnd, isMagnitude ? CalculatedMagnitude : CalculatedCount, MinimumMagnitude,
                isMagnitude ? MagnitudeRawProbabilityBps : CountRawProbabilityBps,
                isMagnitude ? MagnitudeBaseProbabilityBps : CountBaseProbabilityBps,
                isMagnitude ? MagnitudeThresholdSource : CountThresholdSource, HistoryMonths, GeoVersion,
                isMagnitude ? MagnitudeConditionMetAt : CountConditionMetAt, ObservedMaximumMagnitude, ObservedCount, Result);
        }
    }

    private sealed record NaturalWeatherProjection(
        Guid MarketId,
        NaturalWeatherMarketKind Kind,
        string CityCode,
        string CityNameEn,
        string CityNameRu,
        string CityLocativeRu,
        string CountryCode,
        string CountryNameEn,
        string CountryNameRu,
        DateOnly TargetDate,
        string TimeZoneId,
        DateTimeOffset LocalDayStart,
        DateTimeOffset LocalDayEnd,
        int MaximumThresholdCelsius,
        int MinimumThresholdCelsius,
        decimal ForecastMaximumCelsius,
        decimal ForecastMinimumCelsius,
        int MaximumRawProbabilityBps,
        int MaximumBaseProbabilityBps,
        int MinimumRawProbabilityBps,
        int MinimumBaseProbabilityBps,
        NaturalProbabilitySource ProbabilitySource,
        NaturalFallbackReason FallbackReason,
        string? FallbackDetail,
        int EnsembleMembers,
        string EnsembleModel,
        decimal? ActualMaximumCelsius,
        decimal? ActualMinimumCelsius,
        bool? Result)
    {
        public NaturalWeatherMarketDto ToDto()
        {
            var isMaximum = Kind == NaturalWeatherMarketKind.MaximumTemperature;
            return new NaturalWeatherMarketDto(Kind, CityCode, CityNameEn, CityNameRu, CityLocativeRu, CountryCode,
                CountryNameEn, CountryNameRu, TargetDate, TimeZoneId, LocalDayStart, LocalDayEnd,
                isMaximum ? MaximumThresholdCelsius : MinimumThresholdCelsius,
                isMaximum ? ForecastMaximumCelsius : ForecastMinimumCelsius,
                isMaximum ? MaximumRawProbabilityBps : MinimumRawProbabilityBps,
                isMaximum ? MaximumBaseProbabilityBps : MinimumBaseProbabilityBps, ProbabilitySource, FallbackReason,
                FallbackDetail, EnsembleMembers, EnsembleModel, isMaximum ? ActualMaximumCelsius : ActualMinimumCelsius,
                Result);
        }
    }

    private sealed record FootballMatchProjection(
        Guid MarketId,
        FootballMatchWinner Variant,
        string SportKey,
        string LeagueTitleEn,
        string LeagueTitleRu,
        string HomeTeam,
        string AwayTeam,
        DateTimeOffset CommenceTime,
        string ExternalEventId,
        FootballProbabilitySource ProbabilitySource,
        int? HomeScore,
        int? AwayScore,
        FootballMatchWinner? Result)
    {
        public FootballMatchMarketDto ToDto() =>
            new(Variant, SportKey, LeagueTitleEn, LeagueTitleRu, HomeTeam, AwayTeam, CommenceTime, ExternalEventId,
                ProbabilitySource, HomeScore, AwayScore, Result);
    }
}
