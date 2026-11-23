using PredictionMarket.Application.Automation;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Application.Abstractions;

public interface IFootballOddsProvider
{
    string Name { get; }
    bool SuppliesRegulationTimeScores => false;

    /// <summary>
    /// Reads the in-season fixture list for one sport key. The Odds API events endpoint is free.
    /// A failure never carries fixtures, so a caller cannot invent teams or kickoff times.
    /// </summary>
    Task<FootballEventsFetchResult> FetchEventsAsync(string sportKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads h2h odds for a selected set of event ids in one request. Never called per match.
    /// </summary>
    Task<FootballOddsFetchResult> FetchOddsAsync(
        string sportKey,
        IReadOnlyList<string> eventIds,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads scores twice and returns a fixture only when both confirmations agree on identity, completion
    /// and both team scores. Used before any resolution.
    /// </summary>
    Task<FootballScoresFetchResult> FetchConfirmedScoresAsync(
        string sportKey,
        IReadOnlyList<string> eventIds,
        int daysFrom,
        CancellationToken cancellationToken = default);
}

public sealed record FootballOddsSyncResult(
    bool Enabled,
    bool LockAcquired,
    bool SyncRan,
    int LeaguesFetched,
    int MatchesDiscovered,
    int MatchesUpdated,
    int MarketGroupsCreated,
    int OddsQuotesStored,
    int Skipped,
    int Failed,
    int? CreditsRemaining);

public sealed record FootballOddsMonitorResult(
    bool Enabled,
    bool LockAcquired,
    int MarketsClosed,
    int ScoresObserved,
    int MatchesResolved,
    int MatchesStalled,
    int Retried,
    int Failed,
    int? CreditsRemaining);

public interface IFootballOddsAutomationService
{
    Task<FootballOddsSyncResult> RunSyncCycleAsync(CancellationToken cancellationToken = default);
    Task<FootballOddsMonitorResult> RunMonitorCycleAsync(CancellationToken cancellationToken = default);
}

/// <summary>Structured facts behind one football match-winner variant market.</summary>
public sealed record FootballMatchMarketDto(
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
    FootballMatchWinner? Result);

public sealed record FootballProtocolRequest(
    [property: System.Text.Json.Serialization.JsonRequired] int HomeScore,
    [property: System.Text.Json.Serialization.JsonRequired] int AwayScore,
    [property: System.Text.Json.Serialization.JsonRequired] string SourceUrl,
    Guid? IncidentId = null);
public sealed record FootballProtocolView(Guid MatchId, string HomeTeam, string AwayTeam, DateTimeOffset CommenceTime,
    bool CanPropose, bool ReviewsPriorResult, Guid? ProposalId, int? HomeScore, int? AwayScore, string? SourceUrl,
    Guid? ProposedBy, Guid? ConfirmedBy, Guid? IncidentId = null, Guid? PreviousProtocolId = null);

public interface IFootballProtocolService
{
    Task<FootballProtocolView?> GetAsync(Guid marketId, CancellationToken ct);
    Task<Guid> ProposeAsync(Guid matchId, FootballProtocolRequest request, Guid actor, CancellationToken ct);
    Task ConfirmAsync(Guid matchId, Guid proposalId, Guid actor, CancellationToken ct);
}
