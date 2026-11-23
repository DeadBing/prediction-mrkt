using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Application.Automation;
using PredictionMarket.Application.Trading;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Trading;
using PredictionMarket.Infrastructure.Automation;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Safety;

namespace PredictionMarket.Infrastructure.Trading;

internal sealed partial class EfMarketMakerValuationService(PredictionMarketDbContext db, TimeProvider clock,
    MarketMakerPriceData priceData, INaturalWeatherProvider weather, INaturalEarthquakeProvider earthquakes,
    INaturalCountryLocator countries, IFootballOddsProvider football, IEconomicCalendarProvider economy,
    IConfiguration? configuration = null) : IMarketMakerValuationService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private sealed record Question(Market Market, string Model, string BindingHash, object Family);
    private sealed record FootballQuestion(FootballMatchMarket Link, FootballMatch Match);
    private sealed record WeatherQuestion(NaturalWeatherMarket Link, NaturalWeatherOccurrence Occurrence);
    private sealed record EarthquakeQuestion(NaturalEarthquakeMarket Link, NaturalEarthquakeOccurrence Occurrence);
    private sealed record EconomyQuestion(EconomicReleaseMarket Link, EconomicRelease Release);
    private sealed record Calculation(double Probability, DateTimeOffset ObservedAt, TimeSpan Lease, object Inputs);
    // A Worker batch shares this scoped service: one odds request per league, never per match.
    private readonly Dictionary<string, FootballOddsFetchResult> oddsBatch = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FootballEventsFetchResult> fixturesBatch = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, (DateTimeOffset At, NaturalEnsembleFetchResult Result)> weatherBatch = new();
    private readonly Dictionary<(DateTimeOffset Start, decimal Magnitude), (DateTimeOffset At, NaturalEarthquakeFetchResult Result)> earthquakeBatch = new();
    private readonly Dictionary<DateOnly, (DateTimeOffset At, EconomicCalendarFetchResult Result)> economyBatch = new();

    public async Task<MarketMakerValuationPreview> PreviewAsync(Guid marketId, CancellationToken cancellationToken = default)
    {
        try
        {
            var candidate = await CalculateAsync(marketId, null, cancellationToken);
            await PersistAsync(candidate, null, cancellationToken);
            return new(true, null, View(candidate));
        }
        catch (DomainException exception) { return new(false, exception.Message, null); }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or FormatException ||
            exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        { return new(false, "mm_model_source_unavailable", null); }
    }

    public async Task RefreshApprovedAsync(Guid marketId, CancellationToken cancellationToken = default)
    {
        if (!await db.SystemTradingSettings.AsNoTracking().AnyAsync(x => x.Id == SystemTradingSettings.SingletonId &&
            x.Mode == SystemTradingSettings.ExchangeWithMm, cancellationToken)) return;
        // No transaction or economic lock is held while providers run.
        var approved = await (from c in db.MarketMakerCapitals.AsNoTracking()
                              join p in db.MarketMakerCapitalProposals.AsNoTracking() on c.ApprovedProposalId equals p.Id
                              join config in db.MarketMakerConfigs.AsNoTracking() on c.MarketId equals config.MarketId
                              where c.MarketId == marketId && c.ReturnedAt == null && p.ConfirmedAt != null &&
                                  p.CancelledAt == null && config.Enabled && !config.KillSwitch &&
                                  db.Markets.Any(m => m.Id == marketId && db.Events.Any(e => e.Id == m.EventId &&
                                      db.Categories.Any(category => category.Id == e.CategoryId && category.IsActive) &&
                                      db.MarketMakingCategorySettings.Any(category => category.CategoryId == e.CategoryId && category.Enabled)))
                              select p).SingleOrDefaultAsync(cancellationToken);
        if (approved is null) return;
        var request = JsonSerializer.Deserialize<MarketMakerCapitalRequest>(approved.RequestJson)!;
        if (request.AutomaticModel is null) return;
        var market = await db.Markets.AsNoTracking().SingleAsync(x => x.Id == marketId, cancellationToken);
        if (!market.AcceptsOrdersAt(clock.GetUtcNow())) return;
        var current = await MarketMakerQuoteSafety.ReadAsync(db, marketId, cancellationToken);
        if (current is not null && (current.ValidUntil > clock.GetUtcNow().AddSeconds(30) ||
            current.ValidUntil == (market.TradingClosesAt ?? market.ClosesAt))) return;
        var initial = await ValidateApprovalAsync(db, marketId, request, clock.GetUtcNow(), cancellationToken, requireFresh: false);
        var candidate = await CalculateAsync(marketId, approved.Id, cancellationToken);
        if (candidate.Model != request.AutomaticModel || candidate.BindingHash != initial.BindingHash)
            throw new DomainException("mm_model_binding_changed");
        await PersistAsync(candidate, approved.Id, cancellationToken);
    }

    internal static async Task<MarketMakerValuation> ValidateApprovalAsync(PredictionMarketDbContext db, Guid marketId,
        MarketMakerCapitalRequest request, DateTimeOffset now, CancellationToken ct, bool requireFresh = true)
    {
        if (!MarketMakerProbabilityModels.IsSupported(request.AutomaticModel) || request.ValuationId is null || request.FairValue is null)
            throw new DomainException("mm_model_approval_required");
        var initial = await db.MarketMakerValuations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.ValuationId, ct);
        if (initial is null || initial.ApprovedProposalId is not null || initial.MarketId != marketId || initial.Model != request.AutomaticModel ||
            JsonSerializer.Serialize(request.FairValue) != initial.FairValueJson)
            throw new DomainException("mm_model_approval_required");
        var question = await LoadQuestionAsync(db, marketId, ct);
        EnsureNoPublishedResult(question);
        if (initial.BindingHash != question.BindingHash || initial.Model != question.Model)
            throw new DomainException("mm_model_binding_changed");
        if (requireFresh)
            MarketMakerQuoteSafety.ValidateFairValue(question.Market, question.Market.Outcomes.Select(x => x.Id).ToArray(), request.FairValue, now);
        return initial;
    }

    private async Task PersistAsync(MarketMakerValuation candidate, Guid? approvalId, CancellationToken ct)
    {
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        if (approvalId.HasValue) await PlatformSafetyGate.AcquireSharedAndEnsureOperationalAsync(db, ct);
        else await PlatformSafetyGate.AcquireSharedAsync(db, ct);
        await MarketTransactionLock.AcquireAsync(db, candidate.MarketId, ct);
        db.ChangeTracker.Clear();
        var question = await LoadQuestionAsync(db, candidate.MarketId, ct);
        var now = clock.GetUtcNow();
        EnsureForecastable(question, now);
        if (question.BindingHash != candidate.BindingHash) throw new DomainException("mm_model_binding_changed");
        var fair = JsonSerializer.Deserialize<MarketMakerFairValue>(candidate.FairValueJson)!;
        MarketMakerQuoteSafety.ValidateFairValue(question.Market, question.Market.Outcomes.Select(x => x.Id).ToArray(), fair, now);
        if (approvalId.HasValue)
        {
            var current = await db.MarketMakerCapitals.AsNoTracking().SingleOrDefaultAsync(x => x.MarketId == candidate.MarketId, ct);
            if (current?.ApprovedProposalId != approvalId || current.ReturnedAt is not null)
                throw new DomainException("mm_capital_proposal_stale");
            var approved = await db.MarketMakerCapitalProposals.AsNoTracking().SingleAsync(x => x.Id == approvalId, ct);
            var request = JsonSerializer.Deserialize<MarketMakerCapitalRequest>(approved.RequestJson)!;
            var initial = await ValidateApprovalAsync(db, candidate.MarketId, request, now, ct, requireFresh: false);
            if (request.AutomaticModel != candidate.Model || initial.BindingHash != candidate.BindingHash)
                throw new DomainException("mm_model_binding_changed");
            // Concurrent workers may calculate the same reading; serialize here and retain only one identical input.
            if (await db.MarketMakerValuations.AnyAsync(x => x.MarketId == candidate.MarketId &&
                x.ApprovedProposalId == approvalId && x.InputHash == candidate.InputHash, ct)) return;
        }
        db.MarketMakerValuations.Add(candidate);
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
    }

    private async Task<MarketMakerValuation> CalculateAsync(Guid marketId, Guid? approvalId, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is not null) throw new InvalidOperationException("Model I/O requires no economic transaction.");
        var question = await LoadQuestionAsync(db, marketId, ct);
        EnsureForecastable(question, clock.GetUtcNow());
        var outcomes = question.Market.Outcomes;
        if (outcomes.Count != 2) throw new DomainException("mm_model_unsupported");
        var direction = question.Market.Template == MarketTemplate.PriceDirection && outcomes.Any(x => x.Slug == "up");
        var yes = outcomes.SingleOrDefault(x => x.Slug == (direction ? "up" : "yes"));
        var no = outcomes.SingleOrDefault(x => x.Slug == (direction ? "down" : "no"));
        if (yes is null || no is null) throw new DomainException("mm_model_unsupported");
        var calculation = question.Family switch
        {
            FootballQuestion f => await FootballAsync(f, ct), WeatherQuestion w => await WeatherAsync(w, ct),
            EarthquakeQuestion e => await EarthquakeAsync(e, ct), EconomyQuestion e => await EconomyAsync(e, ct),
            Market => await PriceAsync(question.Market, ct), _ => throw new DomainException("mm_model_unsupported")
        };
        var now = clock.GetUtcNow();
        EnsureForecastable(question, now);
        var bps = MarketMakerProbabilityModels.BasisPoints(calculation.Probability);
        var cutoff = question.Market.TradingClosesAt ?? question.Market.ClosesAt;
        var expiry = calculation.ObservedAt + calculation.Lease;
        if (expiry > cutoff) expiry = cutoff;
        var evidence = JsonSerializer.Serialize(new { model = question.Model, question.BindingHash,
            assumptions = "Baseline forecast; empirical calibration not established.", calculation.Inputs }, Json);
        var hash = Hash(evidence);
        var fair = new MarketMakerFairValue($"{question.Model}; evidence sha256:{hash}; baseline forecast", calculation.ObservedAt, expiry,
            new Dictionary<Guid, int> { [yes.Id] = bps, [no.Id] = 10_000 - bps });
        MarketMakerQuoteSafety.ValidateFairValue(question.Market, [yes.Id, no.Id], fair, now);
        return MarketMakerValuation.Create(marketId, approvalId, question.Model, question.BindingHash, hash, evidence,
            JsonSerializer.Serialize(fair), fair.ObservedAt, fair.ValidUntil, now);
    }

    private static async Task<Question> LoadQuestionAsync(PredictionMarketDbContext db, Guid id, CancellationToken ct)
    {
        var m = await db.Markets.AsNoTracking().Include(x => x.Outcomes).SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new DomainException("mm_model_market_not_found");
        object family; object basis; string model;
        switch (m.Template)
        {
            case MarketTemplate.PriceDirection:
                family = m; basis = new { m.SourceProvider, m.SourceSymbol, m.SourceInterval, m.StrikePrice }; model = MarketMakerProbabilityModels.Price; break;
            case MarketTemplate.FootballMatch:
                var f = await db.FootballMatchMarkets.AsNoTracking().SingleOrDefaultAsync(x => x.MarketId == id, ct)
                    ?? throw new DomainException("mm_model_unsupported");
                var match = await db.FootballMatches.AsNoTracking().SingleAsync(x => x.Id == f.MatchId, ct);
                family = new FootballQuestion(f, match); model = MarketMakerProbabilityModels.Football;
                basis = new { match.Id, match.Provider, match.ExternalEventId, match.SportKey, match.HomeTeam, match.AwayTeam, match.CommenceTime, f.Variant }; break;
            case MarketTemplate.NaturalWeather:
                var w = await db.NaturalWeatherMarkets.AsNoTracking().SingleOrDefaultAsync(x => x.MarketId == id, ct)
                    ?? throw new DomainException("mm_model_unsupported");
                var wx = await db.NaturalWeatherOccurrences.AsNoTracking().SingleAsync(x => x.Id == w.OccurrenceId, ct);
                family = new WeatherQuestion(w, wx); model = MarketMakerProbabilityModels.Weather;
                basis = new { wx.Id, wx.Provider, wx.TargetDate, wx.TimeZoneId, wx.LocalDayStart, wx.LocalDayEnd, wx.Latitude, wx.Longitude,
                    wx.Elevation, wx.TemperatureUnit, wx.CellSelection, wx.EnsembleModel, wx.MaximumThresholdCelsius, wx.MinimumThresholdCelsius, w.Kind }; break;
            case MarketTemplate.NaturalEarthquake:
                var e = await db.NaturalEarthquakeMarkets.AsNoTracking().SingleOrDefaultAsync(x => x.MarketId == id, ct)
                    ?? throw new DomainException("mm_model_unsupported");
                var quake = await db.NaturalEarthquakeOccurrences.AsNoTracking().SingleAsync(x => x.Id == e.OccurrenceId, ct);
                family = new EarthquakeQuestion(e, quake); model = MarketMakerProbabilityModels.Earthquake;
                basis = new { quake.Id, quake.Provider, quake.CountryCode, quake.PeriodStart, quake.PeriodEnd, quake.CalculatedMagnitude,
                    quake.CalculatedCount, quake.MinimumMagnitude, quake.GeoVersion, quake.HistoryStart, quake.HistoryEnd,
                    quake.MonthlyCountsJson, quake.MonthlyMaximumMagnitudesJson, e.Kind }; break;
            case MarketTemplate.EconomicRelease:
                var r = await db.EconomicReleaseMarkets.AsNoTracking().SingleOrDefaultAsync(x => x.MarketId == id, ct)
                    ?? throw new DomainException("mm_model_unsupported");
                var release = await db.EconomicReleases.AsNoTracking().SingleAsync(x => x.Id == r.ReleaseId, ct);
                family = new EconomyQuestion(r, release); model = MarketMakerProbabilityModels.Economy;
                basis = new { release.Id, release.Provider, release.ExternalId, release.EventName, release.Country, release.Currency,
                    release.EventType, release.PublishTime, release.PreviousValueNum, release.EpsilonUsed, r.Variant }; break;
            default: throw new DomainException("mm_model_unsupported");
        }
        var binding = JsonSerializer.Serialize(new { m.Id, m.Template, m.Rules, m.OpensAt, m.ClosesAt, m.TradingClosesAt,
            m.ExpectedResolutionAt, outcomes = m.Outcomes.OrderBy(x => x.Id).Select(x => new { x.Id, x.Slug }), basis }, Json);
        return new(m, model, Hash(binding), family);
    }

    private static void EnsureForecastable(Question q, DateTimeOffset now)
    {
        if (!q.Market.AcceptsOrdersAt(now)) throw new DomainException("mm_capital_market_closed");
        EnsureNoPublishedResult(q);
        var boundaryPassed = q.Family switch
        {
            FootballQuestion f => f.Match.CommenceTime <= now,
            WeatherQuestion w => w.Occurrence.LocalDayStart <= now,
            EarthquakeQuestion e => e.Occurrence.PeriodEnd <= now || e.Occurrence.PeriodStart > now,
            EconomyQuestion e => e.Release.PublishTime <= now,
            _ => false
        };
        if (boundaryPassed) throw new DomainException("mm_model_result_known");
    }

    private static void EnsureNoPublishedResult(Question q)
    {
        var known = q.Family switch
        {
            FootballQuestion f => f.Match.ScoreObservedAt.HasValue || f.Match.ResolvedAt.HasValue || f.Match.ProviderDriftNote is not null,
            WeatherQuestion w => w.Occurrence.ActualObservedAt.HasValue || w.Occurrence.ResolvedAt.HasValue,
            EarthquakeQuestion e => e.Occurrence.ResolvedAt.HasValue ||
                (e.Link.Kind == NaturalEarthquakeMarketKind.EarthquakeCount ? e.Occurrence.CountConditionMetAt.HasValue : e.Occurrence.MagnitudeConditionMetAt.HasValue),
            EconomyQuestion e => e.Release.ActualObservedAt.HasValue || e.Release.ActualValueNum.HasValue || e.Release.ProviderDriftNote is not null,
            _ => false
        };
        if (known) throw new DomainException("mm_model_result_known");
    }

    internal static MarketMakerValuationView View(MarketMakerValuation v) => new(v.Id, v.MarketId, v.Model, v.BindingHash,
        v.InputHash, v.EvidenceJson, JsonSerializer.Deserialize<MarketMakerFairValue>(v.FairValueJson)!, v.CreatedAt);
    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
