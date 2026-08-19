using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PredictionMarket.Domain.Automation;
using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Integration;
using PredictionMarket.Domain.Resolution;
using PredictionMarket.Infrastructure.Persistence;
using PredictionMarket.Infrastructure.Trading;

namespace PredictionMarket.Api;

/// <summary>
/// Occurrence-level two-admin resolution for a stalled natural market group. Per-market preview/confirm stay
/// refused so one question can never pay while its sibling stays closed.
/// </summary>
internal static class NaturalOccurrenceAdminEndpoints
{
    public static void Map(RouteGroupBuilder admin)
    {
        admin.MapPost("/natural/earthquakes/{id:guid}/resolution-preview",
            (Guid id, NaturalEarthquakeResolutionPreviewRequest request, PredictionMarketDbContext db,
                System.Security.Claims.ClaimsPrincipal principal, TimeProvider clock, CancellationToken ct) =>
                PreviewEarthquakeAsync(id, request, db, principal.GetUserId(), clock.GetUtcNow(), ct))
            .RequireAntiforgery();
        admin.MapPost("/natural/earthquakes/{id:guid}/resolution-confirm",
            (Guid id, PredictionMarketDbContext db, System.Security.Claims.ClaimsPrincipal principal,
                TimeProvider clock, CancellationToken ct) =>
                ConfirmEarthquakeAsync(id, db, principal.GetUserId(), clock.GetUtcNow(), ct))
            .RequireAntiforgery();
        admin.MapPost("/natural/weather/{id:guid}/resolution-preview",
            (Guid id, NaturalWeatherResolutionPreviewRequest request, PredictionMarketDbContext db,
                System.Security.Claims.ClaimsPrincipal principal, TimeProvider clock, CancellationToken ct) =>
                PreviewWeatherAsync(id, request, db, principal.GetUserId(), clock.GetUtcNow(), ct))
            .RequireAntiforgery();
        admin.MapPost("/natural/weather/{id:guid}/resolution-confirm",
            (Guid id, PredictionMarketDbContext db, System.Security.Claims.ClaimsPrincipal principal,
                TimeProvider clock, CancellationToken ct) =>
                ConfirmWeatherAsync(id, db, principal.GetUserId(), clock.GetUtcNow(), ct))
            .RequireAntiforgery();
    }

    internal static async Task<IResult> PreviewEarthquakeAsync(
        Guid occurrenceId,
        NaturalEarthquakeResolutionPreviewRequest request,
        PredictionMarketDbContext db,
        Guid proposingAdminId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!AdminActionAudit.TryNormalizeReason(request.Reason, out var reason))
            return Results.BadRequest(new
            {
                error = "admin_reason_required",
                detail = $"Укажите содержательную причину длиной от 5 до {AdminActionAudit.MaxReasonLength} символов."
            });

        db.ChangeTracker.Clear();
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        var occurrence = await LoadEarthquakeForUpdateAsync(db, occurrenceId, cancellationToken);
        if (occurrence is null) return Results.NotFound();
        if (occurrence.Status != NaturalOccurrenceStatus.Stalled)
            return Results.Conflict(new
            {
                error = "natural_occurrence_not_stalled",
                detail = "Вручную разрешить можно только застрявшее природное событие."
            });

        var links = await db.NaturalEarthquakeMarkets.Where(x => x.OccurrenceId == occurrence.Id)
            .OrderBy(x => x.MarketId).ToListAsync(cancellationToken);
        var markets = await LockMarketsAsync(db, links.Select(link => link.MarketId), cancellationToken);
        var guard = ValidateStalledGroup(markets, now);
        if (guard is not null) return guard;

        if (await db.MarketResolutions.AnyAsync(x => links.Select(link => link.MarketId).Contains(x.MarketId),
                cancellationToken))
            return Results.Conflict(new { error = "resolution_already_exists" });

        if (occurrence.ObservedMaximumMagnitude is null || occurrence.ObservedCount is null)
        {
            if (request.ObservedMaximumMagnitude is null || request.ObservedCount is null)
                return Results.BadRequest(new
                {
                    error = "natural_observation_required",
                    detail = "Для застрявшего события без подтверждённого наблюдения укажите максимальную магнитуду и число событий."
                });
            occurrence.RecordFinalObservation(request.ObservedMaximumMagnitude.Value, request.ObservedCount.Value,
                request.SourceUrl, request.SourceUrl, now);
        }

        var evidenceJson = BuildEarthquakeEvidence(occurrence, request, proposingAdminId, reason, now);
        var resolutions = new List<MarketResolution>(links.Count);
        foreach (var link in links)
        {
            var market = markets.Single(candidate => candidate.Id == link.MarketId);
            await db.Entry(market).Collection(x => x.Outcomes).LoadAsync(cancellationToken);
            var yes = link.Kind == NaturalEarthquakeMarketKind.MaximumMagnitude
                ? request.MagnitudeYes
                : request.CountYes;
            var resolution = ProposeBinary(db, market, yes, proposingAdminId, evidenceJson, request.SourceUrl, now);
            resolutions.Add(resolution);
        }

        db.OutboxMessages.Add(AdminActionAudit.MarketLifecycle(proposingAdminId, markets[0].Id,
            "natural-earthquake-resolution-preview", markets[0].Status, markets[0].Status, reason, now));
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return Results.Ok(new
        {
            OccurrenceId = occurrence.Id,
            Status = occurrence.Status.ToString(),
            Resolutions = resolutions.Select(resolution => new { resolution.Id, resolution.MarketId, resolution.Status })
        });
    }

    internal static Task<IResult> ConfirmEarthquakeAsync(
        Guid occurrenceId,
        PredictionMarketDbContext db,
        Guid confirmingAdminId,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        ConfirmOccurrenceAsync(
            occurrenceId,
            db,
            confirmingAdminId,
            now,
            cancellationToken,
            LoadEarthquakeForUpdateAsync,
            async (target, token) => await db.NaturalEarthquakeMarkets.Where(x => x.OccurrenceId == target.Id)
                .OrderBy(x => x.MarketId).ToListAsync(token),
            (target, links, resolutions, evidenceJson, confirmedAt) =>
            {
                foreach (var link in links)
                {
                    var resolution = resolutions.Single(candidate => candidate.MarketId == link.MarketId);
                    var winner = db.Outcomes.Local.Single(outcome => outcome.Id == resolution.WinningOutcomeId);
                    link.MarkResolved(resolution.Id, winner.Slug == "yes", confirmedAt);
                }

                var magnitude = links.Single(link => link.Kind == NaturalEarthquakeMarketKind.MaximumMagnitude);
                var count = links.Single(link => link.Kind == NaturalEarthquakeMarketKind.EarthquakeCount);
                target.MarkResolved(magnitude.Result == true, count.Result == true, evidenceJson, confirmedAt);
            });

    internal static async Task<IResult> PreviewWeatherAsync(
        Guid occurrenceId,
        NaturalWeatherResolutionPreviewRequest request,
        PredictionMarketDbContext db,
        Guid proposingAdminId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!AdminActionAudit.TryNormalizeReason(request.Reason, out var reason))
            return Results.BadRequest(new
            {
                error = "admin_reason_required",
                detail = $"Укажите содержательную причину длиной от 5 до {AdminActionAudit.MaxReasonLength} символов."
            });

        db.ChangeTracker.Clear();
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        var occurrence = await LoadWeatherForUpdateAsync(db, occurrenceId, cancellationToken);
        if (occurrence is null) return Results.NotFound();
        if (occurrence.Status != NaturalOccurrenceStatus.Stalled)
            return Results.Conflict(new
            {
                error = "natural_occurrence_not_stalled",
                detail = "Вручную разрешить можно только застрявшее природное событие."
            });

        var links = await db.NaturalWeatherMarkets.Where(x => x.OccurrenceId == occurrence.Id)
            .OrderBy(x => x.MarketId).ToListAsync(cancellationToken);
        var markets = await LockMarketsAsync(db, links.Select(link => link.MarketId), cancellationToken);
        var guard = ValidateStalledGroup(markets, now);
        if (guard is not null) return guard;

        if (await db.MarketResolutions.AnyAsync(x => links.Select(link => link.MarketId).Contains(x.MarketId),
                cancellationToken))
            return Results.Conflict(new { error = "resolution_already_exists" });

        if (occurrence.ActualMaximumCelsius is null || occurrence.ActualMinimumCelsius is null)
        {
            if (request.ActualMaximumCelsius is null || request.ActualMinimumCelsius is null)
                return Results.BadRequest(new
                {
                    error = "natural_observation_required",
                    detail = "Для застрявшего события без подтверждённого наблюдения укажите фактический максимум и минимум."
                });
            occurrence.RecordActual(request.ActualMaximumCelsius.Value, request.ActualMinimumCelsius.Value,
                request.SourceUrl, request.SourceUrl, now);
        }

        var evidenceJson = BuildWeatherEvidence(occurrence, request, proposingAdminId, reason, now);
        var resolutions = new List<MarketResolution>(links.Count);
        foreach (var link in links)
        {
            var market = markets.Single(candidate => candidate.Id == link.MarketId);
            await db.Entry(market).Collection(x => x.Outcomes).LoadAsync(cancellationToken);
            var yes = link.Kind == NaturalWeatherMarketKind.MaximumTemperature
                ? request.MaximumYes
                : request.MinimumYes;
            var resolution = ProposeBinary(db, market, yes, proposingAdminId, evidenceJson, request.SourceUrl, now);
            resolutions.Add(resolution);
        }

        db.OutboxMessages.Add(AdminActionAudit.MarketLifecycle(proposingAdminId, markets[0].Id,
            "natural-weather-resolution-preview", markets[0].Status, markets[0].Status, reason, now));
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return Results.Ok(new
        {
            OccurrenceId = occurrence.Id,
            Status = occurrence.Status.ToString(),
            Resolutions = resolutions.Select(resolution => new { resolution.Id, resolution.MarketId, resolution.Status })
        });
    }

    internal static Task<IResult> ConfirmWeatherAsync(
        Guid occurrenceId,
        PredictionMarketDbContext db,
        Guid confirmingAdminId,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        ConfirmOccurrenceAsync(
            occurrenceId,
            db,
            confirmingAdminId,
            now,
            cancellationToken,
            LoadWeatherForUpdateAsync,
            async (target, token) => await db.NaturalWeatherMarkets.Where(x => x.OccurrenceId == target.Id)
                .OrderBy(x => x.MarketId).ToListAsync(token),
            (target, links, resolutions, evidenceJson, confirmedAt) =>
            {
                foreach (var link in links)
                {
                    var resolution = resolutions.Single(candidate => candidate.MarketId == link.MarketId);
                    var winner = db.Outcomes.Local.Single(outcome => outcome.Id == resolution.WinningOutcomeId);
                    link.MarkResolved(resolution.Id, winner.Slug == "yes", confirmedAt);
                }

                var maximum = links.Single(link => link.Kind == NaturalWeatherMarketKind.MaximumTemperature);
                var minimum = links.Single(link => link.Kind == NaturalWeatherMarketKind.MinimumTemperature);
                target.MarkResolved(maximum.Result == true, minimum.Result == true, evidenceJson, confirmedAt);
            });

    private static async Task<IResult> ConfirmOccurrenceAsync<TOccurrence, TLink>(
        Guid occurrenceId,
        PredictionMarketDbContext db,
        Guid confirmingAdminId,
        DateTimeOffset now,
        CancellationToken cancellationToken,
        Func<PredictionMarketDbContext, Guid, CancellationToken, Task<TOccurrence?>> loadOccurrence,
        Func<TOccurrence, CancellationToken, Task<List<TLink>>> loadLinks,
        Action<TOccurrence, List<TLink>, List<MarketResolution>, string, DateTimeOffset> complete)
        where TOccurrence : class
        where TLink : class
    {
        db.ChangeTracker.Clear();
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        var occurrence = await loadOccurrence(db, occurrenceId, cancellationToken);
        if (occurrence is null) return Results.NotFound();
        var status = occurrence switch
        {
            NaturalEarthquakeOccurrence earthquake => earthquake.Status,
            NaturalWeatherOccurrence weather => weather.Status,
            _ => throw new InvalidOperationException("Unsupported natural occurrence.")
        };
        if (status == NaturalOccurrenceStatus.Resolved)
        {
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return Results.Ok(new { OccurrenceId = occurrenceId, Status = status.ToString() });
        }

        if (status != NaturalOccurrenceStatus.Stalled)
            return Results.Conflict(new
            {
                error = "natural_occurrence_not_stalled",
                detail = "Вручную разрешить можно только застрявшее природное событие."
            });

        var links = await loadLinks(occurrence, cancellationToken);
        var marketIds = links.Select(link => link switch
        {
            NaturalEarthquakeMarket earthquake => earthquake.MarketId,
            NaturalWeatherMarket weather => weather.MarketId,
            _ => throw new InvalidOperationException("Unsupported natural market link.")
        }).OrderBy(id => id).ToArray();
        var markets = await LockMarketsAsync(db, marketIds, cancellationToken);
        var guard = ValidateStalledGroup(markets, now);
        if (guard is not null) return guard;

        var resolutions = new List<MarketResolution>(marketIds.Length);
        foreach (var marketId in marketIds)
        {
            var resolution = await db.MarketResolutions.Include(x => x.Payouts)
                .SingleOrDefaultAsync(x => x.MarketId == marketId, cancellationToken);
            if (resolution is null)
                return Results.Conflict(new
                {
                    error = "natural_occurrence_resolution_not_proposed",
                    detail = "Сначала другой администратор должен предложить решение для обеих сторон события."
                });
            await db.Entry(resolution).Collection(x => x.Payouts).LoadAsync(cancellationToken);
            await db.Entry(markets.Single(market => market.Id == marketId)).Collection(x => x.Outcomes)
                .LoadAsync(cancellationToken);
            resolutions.Add(resolution);
        }

        if (resolutions.Select(resolution => resolution.ProposedByUserId).Distinct().Count() != 1)
            return Results.Conflict(new { error = "natural_occurrence_resolution_incomplete" });
        if (resolutions[0].ProposedByUserId == confirmingAdminId &&
            resolutions.Any(resolution => resolution.Status == ResolutionStatus.Proposed))
            return Results.Conflict(new
            {
                error = "second_admin_required",
                detail = "Автор предварительного решения не может подтвердить его самостоятельно."
            });

        var alreadyConfirmed = resolutions.All(resolution => resolution.Status == ResolutionStatus.Confirmed)
            && markets.All(market => market.Status is MarketStatus.Resolving or MarketStatus.Settling
                or MarketStatus.Settled);
        if (alreadyConfirmed)
        {
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return Results.Ok(new { OccurrenceId = occurrenceId, Status = status.ToString() });
        }

        if (resolutions.Any(resolution => resolution.Status != ResolutionStatus.Proposed) ||
            markets.Any(market => market.Status != MarketStatus.Closed))
            return Results.Conflict(new { error = "natural_occurrence_resolution_incomplete" });

        foreach (var resolution in resolutions)
        {
            var market = markets.Single(candidate => candidate.Id == resolution.MarketId);
            resolution.Confirm(now);
            market.BeginResolving(now);
            db.OutboxMessages.Add(OutboxMessage.CreateMarket("market.resolution-confirmed", market.Id,
                RealtimePayloadJson.Serialize(new
                {
                    MarketId = market.Id,
                    ResolutionId = resolution.Id,
                    ConfirmedByUserId = confirmingAdminId,
                    Automated = false,
                    Family = occurrence is NaturalEarthquakeOccurrence ? "natural-earthquake" : "natural-weather"
                }), now));
        }

        var evidenceJson = resolutions[0].EvidenceJson;
        complete(occurrence, links, resolutions, evidenceJson, now);
        db.OutboxMessages.Add(OutboxMessage.CreateSystem("admin.resolution-confirmed",
            JsonSerializer.Serialize(new
            {
                OccurrenceId = occurrenceId,
                ResolutionIds = resolutions.Select(resolution => resolution.Id).ToArray(),
                ActorUserId = confirmingAdminId,
                ProposedByUserId = resolutions[0].ProposedByUserId
            }), now));
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return Results.Ok(new
        {
            OccurrenceId = occurrenceId,
            Status = NaturalOccurrenceStatus.Resolved.ToString(),
            Resolutions = resolutions.Select(resolution => new { resolution.Id, resolution.MarketId, resolution.Status })
        });
    }

    private static IResult? ValidateStalledGroup(IReadOnlyList<Market> markets, DateTimeOffset now)
    {
        if (markets.Count != 2)
            return Results.Conflict(new
            {
                error = "natural_occurrence_incomplete",
                detail = "Природное событие должно владеть ровно двумя рынками."
            });
        if (markets.Any(market => market.Status != MarketStatus.Closed))
            return Results.Conflict(new { error = "market_must_be_closed" });
        if (markets.Any(market => market.ExpectedResolutionAt is { } expected && now < expected))
        {
            var pending = markets.Select(market => market.ExpectedResolutionAt).Where(value => value.HasValue)
                .Select(value => value!.Value).DefaultIfEmpty(now).Max();
            return Results.Conflict(new { error = "resolution_not_due", expectedResolutionAt = pending });
        }

        return null;
    }

    private static async Task<List<Market>> LockMarketsAsync(
        PredictionMarketDbContext db,
        IEnumerable<Guid> marketIds,
        CancellationToken cancellationToken)
    {
        var ordered = marketIds.OrderBy(id => id).ToArray();
        var markets = new List<Market>(ordered.Length);
        foreach (var marketId in ordered)
        {
            await MarketTransactionLock.AcquireAsync(db, marketId, cancellationToken);
            markets.Add(await MarketTransactionLock.LoadMarketAsync(db, marketId, cancellationToken)
                ?? throw new DomainException("A natural market was not found."));
        }

        return markets;
    }

    private static MarketResolution ProposeBinary(
        PredictionMarketDbContext db,
        Market market,
        bool yes,
        Guid proposingAdminId,
        string evidenceJson,
        string? sourceUrl,
        DateTimeOffset now)
    {
        var winner = market.Outcomes.SingleOrDefault(outcome => outcome.Slug == (yes ? "yes" : "no"))
            ?? throw new DomainException("A natural market must expose exactly the yes and no outcomes.");
        var resolution = MarketResolution.Propose(market.Id, ResolutionMethod.Manual, winner.Id, proposingAdminId,
            evidenceJson, sourceUrl, now);
        foreach (var outcome in market.Outcomes)
            resolution.AddPayout(outcome.Id, outcome.Id == winner.Id ? MarketConstants.PayoutAtoms : 0);
        db.MarketResolutions.Add(resolution);
        return resolution;
    }

    private static string BuildEarthquakeEvidence(
        NaturalEarthquakeOccurrence occurrence,
        NaturalEarthquakeResolutionPreviewRequest request,
        Guid proposingAdminId,
        string reason,
        DateTimeOffset now) =>
        JsonSerializer.Serialize(new
        {
            Family = "natural-earthquake",
            AdminIntervention = true,
            ProposedByUserId = proposingAdminId,
            Reason = reason,
            occurrence.LastError,
            OperatorEvidenceJson = string.IsNullOrWhiteSpace(request.EvidenceJson) ? null : request.EvidenceJson,
            occurrence.Provider,
            occurrence.CountryCode,
            occurrence.PeriodStart,
            occurrence.PeriodEnd,
            occurrence.GeoVersion,
            occurrence.CalculatedMagnitude,
            occurrence.CalculatedCount,
            occurrence.MagnitudeConditionMetAt,
            occurrence.CountConditionMetAt,
            ObservedMaximumMagnitude = occurrence.ObservedMaximumMagnitude,
            ObservedCount = occurrence.ObservedCount,
            MagnitudeYes = request.MagnitudeYes,
            CountYes = request.CountYes,
            RetrievedAt = now
        });

    private static string BuildWeatherEvidence(
        NaturalWeatherOccurrence occurrence,
        NaturalWeatherResolutionPreviewRequest request,
        Guid proposingAdminId,
        string reason,
        DateTimeOffset now) =>
        JsonSerializer.Serialize(new
        {
            Family = "natural-weather",
            AdminIntervention = true,
            ProposedByUserId = proposingAdminId,
            Reason = reason,
            occurrence.LastError,
            OperatorEvidenceJson = string.IsNullOrWhiteSpace(request.EvidenceJson) ? null : request.EvidenceJson,
            occurrence.Provider,
            occurrence.CityCode,
            occurrence.TargetDate,
            occurrence.ActualMaximumCelsius,
            occurrence.ActualMinimumCelsius,
            MaximumYes = request.MaximumYes,
            MinimumYes = request.MinimumYes,
            RetrievedAt = now
        });

    private static Task<NaturalEarthquakeOccurrence?> LoadEarthquakeForUpdateAsync(
        PredictionMarketDbContext db,
        Guid occurrenceId,
        CancellationToken cancellationToken) =>
        db.Database.IsNpgsql()
            ? db.NaturalEarthquakeOccurrences.FromSqlInterpolated(
                    $"SELECT * FROM natural_earthquake_occurrences WHERE \"Id\" = {occurrenceId} FOR UPDATE")
                .SingleOrDefaultAsync(cancellationToken)
            : db.NaturalEarthquakeOccurrences.SingleOrDefaultAsync(x => x.Id == occurrenceId, cancellationToken);

    private static Task<NaturalWeatherOccurrence?> LoadWeatherForUpdateAsync(
        PredictionMarketDbContext db,
        Guid occurrenceId,
        CancellationToken cancellationToken) =>
        db.Database.IsNpgsql()
            ? db.NaturalWeatherOccurrences.FromSqlInterpolated(
                    $"SELECT * FROM natural_weather_occurrences WHERE \"Id\" = {occurrenceId} FOR UPDATE")
                .SingleOrDefaultAsync(cancellationToken)
            : db.NaturalWeatherOccurrences.SingleOrDefaultAsync(x => x.Id == occurrenceId, cancellationToken);
}

public sealed record NaturalEarthquakeResolutionPreviewRequest(
    bool MagnitudeYes,
    bool CountYes,
    string Reason,
    string EvidenceJson,
    string? SourceUrl,
    decimal? ObservedMaximumMagnitude,
    int? ObservedCount);

public sealed record NaturalWeatherResolutionPreviewRequest(
    bool MaximumYes,
    bool MinimumYes,
    string Reason,
    string EvidenceJson,
    string? SourceUrl,
    decimal? ActualMaximumCelsius,
    decimal? ActualMinimumCelsius);
