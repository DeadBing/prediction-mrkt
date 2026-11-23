using PredictionMarket.Domain.Catalog;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Domain.Automation;

/// <summary>
/// One football fixture from The Odds API. Teams, league and kickoff are frozen when the market group is created.
/// Later provider revisions are recorded as drift and never rewrite the traded question.
/// </summary>
public sealed class FootballMatch
{
    public const int MaximumTeamNameLength = 120;
    public const int MaximumLeagueTitleLength = 120;
    public const int MaximumSportKeyLength = 80;
    public const int MaximumExternalIdLength = 32;
    public const int MaximumSkipReasonLength = 300;
    public const int MaximumErrorLength = 2_000;
    public const int MaximumEvidenceLength = 20_000;
    public const string SportSoccer = "soccer";

    private FootballMatch() { }

    private FootballMatch(string provider, string externalEventId, string sportKey, string leagueTitle,
        string homeTeam, string awayTeam, DateTimeOffset commenceTime, DateTimeOffset now)
    {
        Id = Guid.NewGuid();
        Provider = NormalizeProvider(provider);
        ExternalEventId = NormalizeExternalId(externalEventId);
        SportKey = NormalizeSportKey(sportKey);
        LeagueTitle = Text(leagueTitle, MaximumLeagueTitleLength, "Football league title is invalid.");
        HomeTeam = Text(homeTeam, MaximumTeamNameLength, "Football home team is invalid.");
        AwayTeam = Text(awayTeam, MaximumTeamNameLength, "Football away team is invalid.");
        if (string.Equals(HomeTeam, AwayTeam, StringComparison.OrdinalIgnoreCase))
            throw new DomainException("Football home and away teams must be different.");
        CommenceTime = RequireUtc(commenceTime);
        Sport = SportSoccer;
        Status = FootballMatchStatus.Discovered;
        CreatedAt = now;
        UpdatedAt = now;
        LastSyncedAt = now;
    }

    public Guid Id { get; private set; }
    public string Provider { get; private set; } = string.Empty;
    public string ExternalEventId { get; private set; } = string.Empty;
    public string Sport { get; private set; } = SportSoccer;
    public string SportKey { get; private set; } = string.Empty;
    public string LeagueTitle { get; private set; } = string.Empty;
    public string HomeTeam { get; private set; } = string.Empty;
    public string AwayTeam { get; private set; } = string.Empty;
    public DateTimeOffset CommenceTime { get; private set; }
    public FootballMatchStatus Status { get; private set; }
    public string? SkipReason { get; private set; }
    public Guid? PredictionEventId { get; private set; }
    public FootballMatchWinner? Result { get; private set; }
    public int? HomeScore { get; private set; }
    public int? AwayScore { get; private set; }
    public FootballProbabilitySource? ProbabilitySource { get; private set; }
    public string? ProviderDriftNote { get; private set; }
    public string? EvidenceJson { get; private set; }
    public string? SourceUrl { get; private set; }
    public string? VerificationSourceUrl { get; private set; }
    public DateTimeOffset? MarketsCreatedAt { get; private set; }
    public DateTimeOffset? ScoreObservedAt { get; private set; }
    public DateTimeOffset? ResolvedAt { get; private set; }
    public int Attempts { get; private set; }
    public DateTimeOffset? LastAttemptAt { get; private set; }
    public DateTimeOffset? NextAttemptAt { get; private set; }
    public string? LastError { get; private set; }
    public DateTimeOffset LastSyncedAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public bool HasMarkets => PredictionEventId.HasValue;
    public bool IsActive => Status is FootballMatchStatus.MarketsCreated or FootballMatchStatus.AwaitingScore
        or FootballMatchStatus.Stalled;

    public static FootballMatch Create(string provider, string externalEventId, string sportKey, string leagueTitle,
        string homeTeam, string awayTeam, DateTimeOffset commenceTime, DateTimeOffset now) =>
        new(provider, externalEventId, sportKey, leagueTitle, homeTeam, awayTeam, commenceTime, now);

    /// <summary>
    /// Applies a fresh fixture list reading. Identity fields may move only while the match has no markets.
    /// </summary>
    public void ApplyFixtureReading(string sportKey, string leagueTitle, string homeTeam, string awayTeam,
        DateTimeOffset commenceTime, DateTimeOffset now)
    {
        if (HasMarkets)
        {
            var drift = DescribeDrift(sportKey, leagueTitle, homeTeam, awayTeam, commenceTime);
            if (drift is not null) ProviderDriftNote = Trim(drift, MaximumSkipReasonLength);
        }
        else
        {
            var sport = NormalizeSportKey(sportKey);
            var league = Text(leagueTitle, MaximumLeagueTitleLength, "Football league title is invalid.");
            var home = Text(homeTeam, MaximumTeamNameLength, "Football home team is invalid.");
            var away = Text(awayTeam, MaximumTeamNameLength, "Football away team is invalid.");
            var kickoff = RequireUtc(commenceTime);
            if (string.Equals(home, away, StringComparison.OrdinalIgnoreCase))
                throw new DomainException("Football home and away teams must be different.");
            (SportKey, LeagueTitle, HomeTeam, AwayTeam, CommenceTime) = (sport, league, home, away, kickoff);
        }
        LastSyncedAt = now;
        UpdatedAt = now;
    }

    public void RecordSkipReason(string? reason, DateTimeOffset now)
    {
        if (HasMarkets) return;
        SkipReason = string.IsNullOrWhiteSpace(reason) ? null : Trim(reason, MaximumSkipReasonLength);
        UpdatedAt = now;
    }

    public void AttachMarketGroup(Guid predictionEventId, FootballProbabilitySource probabilitySource, DateTimeOffset now)
    {
        if (HasMarkets) throw new DomainException("The football match already has a market group.");
        if (Status != FootballMatchStatus.Discovered)
            throw new DomainException("Only a discovered football match can receive markets.");
        PredictionEventId = predictionEventId;
        ProbabilitySource = probabilitySource;
        SkipReason = null;
        Status = FootballMatchStatus.MarketsCreated;
        MarketsCreatedAt = now;
        UpdatedAt = now;
    }

    public void MarkAwaitingScore(DateTimeOffset now)
    {
        if (Status is FootballMatchStatus.Resolved) return;
        if (Status is FootballMatchStatus.Discovered)
            throw new DomainException("A football match without markets cannot await a score.");
        if (Status is FootballMatchStatus.MarketsCreated) Status = FootballMatchStatus.AwaitingScore;
        UpdatedAt = now;
    }

    public void MarkStalled(DateTimeOffset now)
    {
        if (Status is not (FootballMatchStatus.MarketsCreated or FootballMatchStatus.AwaitingScore)) return;
        Status = FootballMatchStatus.Stalled;
        UpdatedAt = now;
    }

    public void RecordScore(int homeScore, int awayScore, string? sourceUrl, string? verificationSourceUrl,
        DateTimeOffset now)
    {
        if (Status is FootballMatchStatus.Resolved) return;
        if (!HasMarkets) throw new DomainException("Only a football match with markets can record a score.");
        if (homeScore < 0 || awayScore < 0) throw new DomainException("Football scores cannot be negative.");
        HomeScore = homeScore;
        AwayScore = awayScore;
        SourceUrl = Url(sourceUrl);
        VerificationSourceUrl = Url(verificationSourceUrl);
        ScoreObservedAt ??= now;
        UpdatedAt = now;
    }

    public void RecordOfficialScore(FootballProtocol protocol, DateTimeOffset now)
        => RecordOfficialScore(protocol.MatchId, protocol.ConfirmedAt, protocol.HomeScore, protocol.AwayScore,
            protocol.SourceUrl, protocol.ProposedAt, now);

    public void RecordOfficialScore(FootballProtocolRevision revision, DateTimeOffset now)
        => RecordOfficialScore(revision.MatchId, revision.ConfirmedAt, revision.HomeScore, revision.AwayScore,
            revision.SourceUrl, revision.ProposedAt, now);

    private void RecordOfficialScore(Guid matchId, DateTimeOffset? confirmedAt, int homeScore, int awayScore,
        string sourceUrl, DateTimeOffset proposedAt, DateTimeOffset now)
    {
        if (matchId != Id || !confirmedAt.HasValue || !HasMarkets)
            throw new DomainException("football_protocol_closed");
        HomeScore = homeScore;
        AwayScore = awayScore;
        SourceUrl = VerificationSourceUrl = sourceUrl;
        ScoreObservedAt = proposedAt;
        UpdatedAt = now;
        // A correction changes the displayed score and winner. The original evidence and resolution time stay on record.
        if (Status == FootballMatchStatus.Resolved)
            Result = HomeScore == AwayScore ? FootballMatchWinner.Draw : HomeScore > AwayScore ? FootballMatchWinner.Home : FootballMatchWinner.Away;
    }

    public void MarkResolved(FootballMatchWinner winner, string evidenceJson, DateTimeOffset now)
    {
        if (Status == FootballMatchStatus.Resolved) return;
        if (HomeScore is null || AwayScore is null)
            throw new DomainException("A football match cannot resolve without both scores.");
        if (string.IsNullOrWhiteSpace(evidenceJson) || evidenceJson.Length > MaximumEvidenceLength)
            throw new DomainException("Football match evidence is invalid.");
        Result = winner;
        EvidenceJson = evidenceJson;
        Status = FootballMatchStatus.Resolved;
        ResolvedAt ??= now;
        NextAttemptAt = null;
        LastError = null;
        UpdatedAt = now;
    }

    public void ScheduleRetry(string error, DateTimeOffset nextAttemptAt, DateTimeOffset now)
    {
        if (Status == FootballMatchStatus.Resolved) return;
        if (nextAttemptAt <= now) throw new DomainException("Automation retry must be scheduled in the future.");
        Attempts = checked(Attempts + 1);
        LastAttemptAt = now;
        NextAttemptAt = nextAttemptAt;
        LastError = Trim(string.IsNullOrWhiteSpace(error) ? "Unknown football-odds error." : error, MaximumErrorLength);
        UpdatedAt = now;
    }

    public void ClearRetry(DateTimeOffset now)
    {
        NextAttemptAt = null;
        LastError = null;
        UpdatedAt = now;
    }

    private string? DescribeDrift(string sportKey, string leagueTitle, string homeTeam, string awayTeam,
        DateTimeOffset commenceTime)
    {
        var utc = commenceTime.ToUniversalTime();
        var details = new List<string>(4);
        if (!string.Equals(NormalizeSportKey(sportKey), SportKey, StringComparison.Ordinal))
            details.Add($"sport key moved to {sportKey}");
        if (!string.Equals(leagueTitle.Trim(), LeagueTitle, StringComparison.Ordinal))
            details.Add("league title revised");
        if (!string.Equals(homeTeam.Trim(), HomeTeam, StringComparison.Ordinal) ||
            !string.Equals(awayTeam.Trim(), AwayTeam, StringComparison.Ordinal))
            details.Add("team names revised");
        if (utc != CommenceTime)
            details.Add($"kickoff moved from {CommenceTime:O} to {utc:O}");
        return details.Count == 0
            ? null
            : $"Provider drift after market creation: {string.Join("; ", details)}. The frozen basis is unchanged.";
    }

    internal static string NormalizeProvider(string value)
    {
        var provider = Text(value, 40, "Football match provider is invalid.").ToLowerInvariant();
        if (provider is not ("oddsapi" or "mock"))
            throw new DomainException("Football match provider is not supported.");
        return provider;
    }

    internal static string NormalizeExternalId(string value)
    {
        var externalId = Text(value, MaximumExternalIdLength, "Football match external id is invalid.");
        if (externalId.Any(character => !char.IsAsciiLetterOrDigit(character)))
            throw new DomainException("Football match external id contains unsupported characters.");
        return externalId;
    }

    internal static string NormalizeSportKey(string value)
    {
        var sportKey = Text(value, MaximumSportKeyLength, "Football sport key is invalid.").ToLowerInvariant();
        if (sportKey.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '_'))
            throw new DomainException("Football sport key contains unsupported characters.");
        if (!sportKey.StartsWith("soccer_", StringComparison.Ordinal))
            throw new DomainException("Only soccer sport keys are accepted.");
        return sportKey;
    }

    private static DateTimeOffset RequireUtc(DateTimeOffset value)
    {
        if (value.Offset != TimeSpan.Zero) throw new DomainException("Football kickoff must be stored in UTC.");
        return value;
    }

    private static string Text(string value, int maximumLength, string error)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length == 0 || text.Length > maximumLength) throw new DomainException(error);
        return text;
    }

    private static string? Url(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (text.Length > 2_048) throw new DomainException("Football match source URL is too long.");
        return text;
    }

    private static string Trim(string value, int maximumLength)
    {
        var text = value.Trim();
        return text.Length <= maximumLength ? text : text[..maximumLength];
    }
}

/// <summary>Links one fixture to the binary market that carries a single Home/Draw/Away variant.</summary>
public sealed class FootballMatchMarket
{
    private FootballMatchMarket() { }

    private FootballMatchMarket(Guid matchId, Guid marketId, FootballMatchWinner variant, DateTimeOffset now)
    {
        Id = Guid.NewGuid();
        MatchId = matchId;
        MarketId = marketId;
        Variant = variant;
        CreatedAt = now;
    }

    public Guid Id { get; private set; }
    public Guid MatchId { get; private set; }
    public Guid MarketId { get; private set; }
    public FootballMatchWinner Variant { get; private set; }
    public Guid? ResolutionId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? ResolvedAt { get; private set; }

    public static FootballMatchMarket Create(Guid matchId, Guid marketId, FootballMatchWinner variant, DateTimeOffset now) =>
        new(matchId, marketId, variant, now);

    public void MarkResolved(Guid resolutionId, DateTimeOffset now)
    {
        if (ResolutionId.HasValue) return;
        ResolutionId = resolutionId;
        ResolvedAt = now;
    }
}

/// <summary>Configured football competition. The MVP seeds Bundesliga and UEFA Champions League.</summary>
public sealed class FootballLeague
{
    private FootballLeague() { }

    private FootballLeague(string sportKey, string titleEn, string titleRu, int sortOrder, DateTimeOffset now)
    {
        Id = Guid.NewGuid();
        SportKey = FootballMatch.NormalizeSportKey(sportKey);
        TitleEn = Category.Required(titleEn, FootballMatch.MaximumLeagueTitleLength);
        TitleRu = Category.Required(titleRu, FootballMatch.MaximumLeagueTitleLength);
        IsActive = true;
        SortOrder = sortOrder;
        CreatedAt = now;
        UpdatedAt = now;
    }

    public Guid Id { get; private set; }
    public string SportKey { get; private set; } = string.Empty;
    public string TitleEn { get; private set; } = string.Empty;
    public string TitleRu { get; private set; } = string.Empty;
    public bool IsActive { get; private set; }
    public int SortOrder { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public static FootballLeague Create(string sportKey, string titleEn, string titleRu, int sortOrder, DateTimeOffset now) =>
        new(sportKey, titleEn, titleRu, sortOrder, now);

    public void Update(string titleEn, string titleRu, int sortOrder, bool isActive, DateTimeOffset now)
    {
        TitleEn = Category.Required(titleEn, FootballMatch.MaximumLeagueTitleLength);
        TitleRu = Category.Required(titleRu, FootballMatch.MaximumLeagueTitleLength);
        SortOrder = sortOrder;
        IsActive = isActive;
        UpdatedAt = now;
    }
}

/// <summary>Immutable bookmaker quote captured for a selected fixture. Never mutates market structure.</summary>
public sealed class FootballOddsQuote
{
    public const int MaximumBookmakerLength = 80;
    public const int MaximumOutcomeLength = 120;

    private FootballOddsQuote() { }

    private FootballOddsQuote(Guid matchId, string externalEventId, string bookmaker, string market, string outcome,
        decimal price, DateTimeOffset lastUpdate, DateTimeOffset fetchedAt)
    {
        if (price <= 0) throw new DomainException("Football odds price must be positive.");
        Id = Guid.NewGuid();
        MatchId = matchId;
        ExternalEventId = FootballMatch.NormalizeExternalId(externalEventId);
        Bookmaker = Category.Required(bookmaker, MaximumBookmakerLength);
        Market = Category.Required(market, 20).ToLowerInvariant();
        if (Market != "h2h") throw new DomainException("Only the h2h market may be stored.");
        Outcome = Category.Required(outcome, MaximumOutcomeLength);
        Price = price;
        LastUpdate = lastUpdate.ToUniversalTime();
        FetchedAt = fetchedAt.ToUniversalTime();
    }

    public Guid Id { get; private set; }
    public Guid MatchId { get; private set; }
    public string ExternalEventId { get; private set; } = string.Empty;
    public string Bookmaker { get; private set; } = string.Empty;
    public string Market { get; private set; } = "h2h";
    public string Outcome { get; private set; } = string.Empty;
    public decimal Price { get; private set; }
    public DateTimeOffset LastUpdate { get; private set; }
    public DateTimeOffset FetchedAt { get; private set; }

    public static FootballOddsQuote Create(Guid matchId, string externalEventId, string bookmaker, string market,
        string outcome, decimal price, DateTimeOffset lastUpdate, DateTimeOffset fetchedAt) =>
        new(matchId, externalEventId, bookmaker, market, outcome, price, lastUpdate, fetchedAt);
}

/// <summary>One outbound Odds API call, including free endpoints, for credit audit.</summary>
public sealed class FootballOddsApiRequestLog
{
    public const int MaximumEndpointLength = 400;
    public const int MaximumErrorLength = 2_000;

    private FootballOddsApiRequestLog() { }

    private FootballOddsApiRequestLog(DateTimeOffset timestamp, string endpoint, string requestType, string? sportKey,
        int creditsUsed, int? creditsRemaining, int? creditsUsedTotal, bool success, string? error, int? httpStatus)
    {
        if (creditsUsed < 0) throw new DomainException("Credits used cannot be negative.");
        Id = Guid.NewGuid();
        Timestamp = timestamp.ToUniversalTime();
        Endpoint = Category.Required(endpoint, MaximumEndpointLength);
        RequestType = Category.Required(requestType, 40).ToLowerInvariant();
        SportKey = string.IsNullOrWhiteSpace(sportKey) ? null : FootballMatch.NormalizeSportKey(sportKey);
        CreditsUsed = creditsUsed;
        CreditsRemaining = creditsRemaining;
        CreditsUsedTotal = creditsUsedTotal;
        Success = success;
        Error = string.IsNullOrWhiteSpace(error) ? null : Trim(error, MaximumErrorLength);
        HttpStatus = httpStatus;
    }

    public Guid Id { get; private set; }
    public DateTimeOffset Timestamp { get; private set; }
    public string Endpoint { get; private set; } = string.Empty;
    public string RequestType { get; private set; } = string.Empty;
    public string? SportKey { get; private set; }
    public int CreditsUsed { get; private set; }
    public int? CreditsRemaining { get; private set; }
    public int? CreditsUsedTotal { get; private set; }
    public bool Success { get; private set; }
    public string? Error { get; private set; }
    public int? HttpStatus { get; private set; }

    public static FootballOddsApiRequestLog Create(DateTimeOffset timestamp, string endpoint, string requestType,
        string? sportKey, int creditsUsed, int? creditsRemaining, int? creditsUsedTotal, bool success, string? error,
        int? httpStatus) =>
        new(timestamp, endpoint, requestType, sportKey, creditsUsed, creditsRemaining, creditsUsedTotal, success,
            error, httpStatus);

    private static string Trim(string value, int maximumLength)
    {
        var text = value.Trim();
        return text.Length <= maximumLength ? text : text[..maximumLength];
    }
}

/// <summary>Tracks the last successful fixture-list fetch so the worker can honour the configured interval.</summary>
public sealed class FootballOddsSyncState
{
    private FootballOddsSyncState() { }

    private FootballOddsSyncState(string provider, DateTimeOffset now)
    {
        Id = Guid.NewGuid();
        Provider = FootballMatch.NormalizeProvider(provider);
        CreatedAt = now;
        UpdatedAt = now;
    }

    public Guid Id { get; private set; }
    public string Provider { get; private set; } = string.Empty;
    public DateTimeOffset? LastRunAt { get; private set; }
    public DateTimeOffset? LastSuccessAt { get; private set; }
    public DateTimeOffset? NextEligibleAt { get; private set; }
    public int? LastCreditsRemaining { get; private set; }
    public int Attempts { get; private set; }
    public string? LastError { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public static FootballOddsSyncState Create(string provider, DateTimeOffset now) => new(provider, now);

    public bool IsDue(DateTimeOffset now) => !NextEligibleAt.HasValue || NextEligibleAt.Value <= now;

    public void RecordSuccess(DateTimeOffset now, TimeSpan interval, int? creditsRemaining)
    {
        LastRunAt = now;
        LastSuccessAt = now;
        NextEligibleAt = now.Add(interval);
        LastCreditsRemaining = creditsRemaining;
        Attempts = 0;
        LastError = null;
        UpdatedAt = now;
    }

    public void RecordFailure(string error, DateTimeOffset now, TimeSpan retryDelay)
    {
        Attempts = checked(Attempts + 1);
        LastRunAt = now;
        NextEligibleAt = now.Add(retryDelay);
        var text = string.IsNullOrWhiteSpace(error) ? "Unknown football-odds sync error." : error.Trim();
        LastError = text.Length <= FootballMatch.MaximumErrorLength ? text : text[..FootballMatch.MaximumErrorLength];
        UpdatedAt = now;
    }
}

/// <summary>Durable monthly reservation so overlapping workers cannot exceed the Odds API quota.</summary>
public sealed class FootballOddsMonthlyCreditUsage
{
    private FootballOddsMonthlyCreditUsage() { }

    private FootballOddsMonthlyCreditUsage(int utcYear, int utcMonth, int credits, DateTimeOffset now)
    {
        if (utcYear < 2000 || utcMonth is < 1 or > 12)
            throw new DomainException("Football odds credit month is invalid.");
        if (credits <= 0) throw new DomainException("Football odds credit reservation must be positive.");
        UtcYear = utcYear;
        UtcMonth = utcMonth;
        CreditsUsed = credits;
        UpdatedAt = now.ToUniversalTime();
    }

    public int UtcYear { get; private set; }
    public int UtcMonth { get; private set; }
    public int CreditsUsed { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public static FootballOddsMonthlyCreditUsage Create(int utcYear, int utcMonth, int credits, DateTimeOffset now) =>
        new(utcYear, utcMonth, credits, now);

    public bool TryReserve(int credits, int limit, DateTimeOffset now)
    {
        if (credits <= 0 || limit <= 0) throw new DomainException("Football odds credit limits must be positive.");
        if (CreditsUsed > limit - credits) return false;
        CreditsUsed += credits;
        UpdatedAt = now.ToUniversalTime();
        return true;
    }

    public void Adjust(int delta, DateTimeOffset now)
    {
        var next = checked(CreditsUsed + delta);
        if (next < 0) throw new DomainException("Football odds credit usage cannot be negative.");
        CreditsUsed = next;
        UpdatedAt = now.ToUniversalTime();
    }
}
