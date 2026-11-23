using System.Globalization;
using PredictionMarket.Domain.Common;

namespace PredictionMarket.Application.Automation;

/// <summary>One in-season fixture exactly as the provider reported it.</summary>
public sealed record FootballFixtureEntry(
    string ExternalEventId,
    string SportKey,
    string SportTitle,
    string HomeTeam,
    string AwayTeam,
    DateTimeOffset CommenceTime);

/// <summary>One bookmaker h2h price for a selected fixture.</summary>
public sealed record FootballOddsQuoteEntry(
    string ExternalEventId,
    string Bookmaker,
    string OutcomeName,
    decimal Price,
    DateTimeOffset LastUpdate,
    DateTimeOffset? MarketLastUpdate = null);

/// <summary>A completed or in-progress score reading. Resolution requires <see cref="Completed"/>.</summary>
public sealed record FootballScoreEntry(
    string ExternalEventId,
    string SportKey,
    string HomeTeam,
    string AwayTeam,
    bool Completed,
    int? HomeScore,
    int? AwayScore,
    DateTimeOffset? LastUpdate, DateTimeOffset? Kickoff = null);

public sealed record FootballEventsFetchResult(
    IReadOnlyList<FootballFixtureEntry>? Fixtures,
    string? SourceUrl,
    string? RetryableError,
    int? CreditsUsed,
    int? CreditsRemaining,
    int? CreditsUsedTotal)
{
    public bool IsAvailable => Fixtures is not null;

    public static FootballEventsFetchResult Available(
        IReadOnlyList<FootballFixtureEntry> fixtures,
        string? sourceUrl,
        int? creditsUsed = 0,
        int? creditsRemaining = null,
        int? creditsUsedTotal = null) =>
        new(fixtures, sourceUrl, null, creditsUsed, creditsRemaining, creditsUsedTotal);

    public static FootballEventsFetchResult Retryable(string error, int? creditsUsed = null, int? creditsRemaining = null,
        int? creditsUsedTotal = null) =>
        new(null, null, string.IsNullOrWhiteSpace(error) ? "Football events provider is unavailable." : error.Trim(),
            creditsUsed, creditsRemaining, creditsUsedTotal);
}

public sealed record FootballOddsFetchResult(
    IReadOnlyList<FootballOddsQuoteEntry>? Quotes,
    string? SourceUrl,
    string? RetryableError,
    int? CreditsUsed,
    int? CreditsRemaining,
    int? CreditsUsedTotal)
{
    public bool IsAvailable => Quotes is not null;

    public static FootballOddsFetchResult Available(
        IReadOnlyList<FootballOddsQuoteEntry> quotes,
        string? sourceUrl,
        int? creditsUsed,
        int? creditsRemaining,
        int? creditsUsedTotal) =>
        new(quotes, sourceUrl, null, creditsUsed, creditsRemaining, creditsUsedTotal);

    public static FootballOddsFetchResult Retryable(string error, int? creditsUsed = null, int? creditsRemaining = null,
        int? creditsUsedTotal = null) =>
        new(null, null, string.IsNullOrWhiteSpace(error) ? "Football odds provider is unavailable." : error.Trim(),
            creditsUsed, creditsRemaining, creditsUsedTotal);
}

public sealed record FootballScoresFetchResult(
    IReadOnlyList<FootballScoreEntry>? Scores,
    string? SourceUrl,
    string? VerificationSourceUrl,
    string? RetryableError,
    int? CreditsUsed,
    int? CreditsRemaining,
    int? CreditsUsedTotal)
{
    public bool IsAvailable => Scores is not null;

    public static FootballScoresFetchResult Available(
        IReadOnlyList<FootballScoreEntry> scores,
        string? sourceUrl,
        string? verificationSourceUrl,
        int? creditsUsed,
        int? creditsRemaining,
        int? creditsUsedTotal) =>
        new(scores, sourceUrl, verificationSourceUrl, null, creditsUsed, creditsRemaining, creditsUsedTotal);

    public static FootballScoresFetchResult Retryable(string error, int? creditsUsed = null, int? creditsRemaining = null,
        int? creditsUsedTotal = null) =>
        new(null, null, null, string.IsNullOrWhiteSpace(error) ? "Football scores provider is unavailable." : error.Trim(),
            creditsUsed, creditsRemaining, creditsUsedTotal);
}

public sealed record FootballMatchWindow(
    DateTimeOffset OpensAt,
    DateTimeOffset TradingClosesAt,
    DateTimeOffset ClosesAt,
    DateTimeOffset ExpectedResolutionAt);

public static class FootballMatchPlanner
{
    public static readonly TimeSpan DefaultBettingCutoff = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan DefaultMinimumLead = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan DefaultObservationDelay = TimeSpan.FromHours(2);
    public static readonly TimeSpan DefaultStallAfter = TimeSpan.FromHours(24);
    public const int DefaultMaxActiveEvents = 20;
    public const string AutomationKeyPrefix = "football-match:v1";

    public static IReadOnlyList<FootballMatchWinner> Variants { get; } =
        [FootballMatchWinner.Home, FootballMatchWinner.Draw, FootballMatchWinner.Away];

    /// <summary>
    /// Plans the market window from kickoff. Betting ends <paramref name="bettingCutoff"/> before commence;
    /// the market closes at kickoff; resolution becomes eligible after the observation delay.
    /// Returns null when there is not enough lead time to open a tradeable market.
    /// </summary>
    public static FootballMatchWindow? TryPlan(
        DateTimeOffset commenceTime,
        DateTimeOffset now,
        TimeSpan bettingCutoff,
        TimeSpan minimumLead,
        TimeSpan observationDelay)
    {
        if (bettingCutoff <= TimeSpan.Zero) bettingCutoff = DefaultBettingCutoff;
        if (minimumLead <= TimeSpan.Zero) minimumLead = DefaultMinimumLead;
        if (observationDelay <= TimeSpan.Zero) observationDelay = DefaultObservationDelay;
        var kickoff = commenceTime.ToUniversalTime();
        var utcNow = now.ToUniversalTime();
        var tradingClosesAt = kickoff - bettingCutoff;
        if (tradingClosesAt <= utcNow + minimumLead) return null;
        if (tradingClosesAt <= utcNow) return null;
        return new FootballMatchWindow(utcNow, tradingClosesAt, kickoff, kickoff + observationDelay);
    }

    public static DateTimeOffset StallsAt(DateTimeOffset commenceTime, TimeSpan stallAfter) =>
        commenceTime.ToUniversalTime() + (stallAfter <= TimeSpan.Zero ? DefaultStallAfter : stallAfter);

    public static string AutomationKey(string provider, string externalEventId) =>
        $"{AutomationKeyPrefix}:{Normalize(provider)}:{Normalize(externalEventId)}";

    public static string EventSlug(string provider, string externalEventId) =>
        $"fb-{Normalize(provider)}-{Normalize(externalEventId)}";

    public static string MarketSlug(string provider, string externalEventId, FootballMatchWinner variant) =>
        $"{EventSlug(provider, externalEventId)}-{VariantSlug(variant)}";

    public static string SeriesKey(string provider, string sportKey) =>
        $"football:{Normalize(provider)}:{Normalize(sportKey)}";

    public static string VariantSlug(FootballMatchWinner variant) => variant switch
    {
        FootballMatchWinner.Home => "home",
        FootballMatchWinner.Draw => "draw",
        FootballMatchWinner.Away => "away",
        _ => throw new DomainException("Unknown football-match variant.")
    };

    public static IReadOnlyList<FootballFixtureEntry> SelectNearest(
        IEnumerable<FootballFixtureEntry> fixtures,
        DateTimeOffset now,
        int remainingSlots)
    {
        if (remainingSlots <= 0) return [];
        return fixtures
            .Where(fixture => fixture.CommenceTime > now)
            .OrderBy(fixture => fixture.CommenceTime)
            .ThenBy(fixture => fixture.ExternalEventId, StringComparer.Ordinal)
            .Take(remainingSlots)
            .ToArray();
    }

    public static int ScoreDaysFrom(DateTimeOffset commenceTime, DateTimeOffset now)
    {
        var elapsed = now.ToUniversalTime() - commenceTime.ToUniversalTime();
        if (elapsed <= TimeSpan.FromDays(1)) return 1;
        if (elapsed <= TimeSpan.FromDays(2)) return 2;
        return 3;
    }

    private static string Normalize(string value) => (value ?? string.Empty).Trim().ToLowerInvariant();
}

/// <summary>
/// Turns bookmaker h2h prices into three YES probabilities that sum to 10,000 bps.
/// Missing or unusable odds fall back to a documented even-ish split; they never invent a winner.
/// </summary>
public static class FootballMatchProbabilities
{
    public const int FallbackHomeBps = 4_000;
    public const int FallbackDrawBps = 2_000;
    public const int FallbackAwayBps = 4_000;
    public const int MinimumYesBps = 500;
    public const int MaximumYesBps = 9_500;

    public sealed record Snapshot(
        int HomeYesBps,
        int DrawYesBps,
        int AwayYesBps,
        FootballProbabilitySource Source)
    {
        public int ForVariant(FootballMatchWinner variant) => variant switch
        {
            FootballMatchWinner.Home => HomeYesBps,
            FootballMatchWinner.Draw => DrawYesBps,
            FootballMatchWinner.Away => AwayYesBps,
            _ => throw new DomainException("Unknown football-match variant.")
        };
    }

    public static Snapshot Fallback { get; } = new(FallbackHomeBps, FallbackDrawBps, FallbackAwayBps,
        FootballProbabilitySource.Fallback);

    public static Snapshot Resolve(
        string homeTeam,
        string awayTeam,
        IReadOnlyList<FootballOddsQuoteEntry> quotes)
    {
        if (quotes.Count == 0) return Fallback;
        var home = MedianImplied(quotes, homeTeam);
        var draw = MedianImplied(quotes, "Draw");
        var away = MedianImplied(quotes, awayTeam);
        if (home is null || draw is null || away is null) return Fallback;

        var total = home.Value + draw.Value + away.Value;
        if (total <= 0) return Fallback;
        var rawHome = (int)Math.Round(home.Value / total * MarketConstants.ProbabilityBasisPoints, MidpointRounding.AwayFromZero);
        var rawDraw = (int)Math.Round(draw.Value / total * MarketConstants.ProbabilityBasisPoints, MidpointRounding.AwayFromZero);
        var rawAway = MarketConstants.ProbabilityBasisPoints - rawHome - rawDraw;
        return Allocate(rawHome, rawDraw, rawAway);
    }

    private static Snapshot Allocate(int home, int draw, int away)
    {
        var values = new[] { home, draw, away };
        for (var pass = 0; pass < 6; pass++)
        {
            for (var i = 0; i < values.Length; i++)
                values[i] = Math.Clamp(values[i], MinimumYesBps, MaximumYesBps);
            var delta = MarketConstants.ProbabilityBasisPoints - values.Sum();
            if (delta == 0)
                return new Snapshot(values[0], values[1], values[2], FootballProbabilitySource.ConsensusOdds);

            if (delta > 0)
            {
                var index = IndexWithMostRoom(values, towardMaximum: true);
                var room = MaximumYesBps - values[index];
                if (room <= 0) break;
                values[index] += Math.Min(delta, room);
            }
            else
            {
                var index = IndexWithMostRoom(values, towardMaximum: false);
                var room = values[index] - MinimumYesBps;
                if (room <= 0) break;
                values[index] -= Math.Min(-delta, room);
            }
        }

        return Fallback;
    }

    private static int IndexWithMostRoom(IReadOnlyList<int> values, bool towardMaximum)
    {
        var best = 0;
        var bestRoom = towardMaximum ? MaximumYesBps - values[0] : values[0] - MinimumYesBps;
        for (var i = 1; i < values.Count; i++)
        {
            var room = towardMaximum ? MaximumYesBps - values[i] : values[i] - MinimumYesBps;
            if (room <= bestRoom) continue;
            best = i;
            bestRoom = room;
        }

        return best;
    }

    private static decimal? MedianImplied(IReadOnlyList<FootballOddsQuoteEntry> quotes, string outcomeName)
    {
        var implied = quotes
            .Where(quote => string.Equals(quote.OutcomeName, outcomeName, StringComparison.OrdinalIgnoreCase) &&
                            quote.Price > 1m)
            .Select(quote => 1m / quote.Price)
            .OrderBy(value => value)
            .ToArray();
        if (implied.Length == 0) return null;
        var mid = implied.Length / 2;
        return implied.Length % 2 == 1 ? implied[mid] : (implied[mid - 1] + implied[mid]) / 2m;
    }
}

public static class FootballMatchResolver
{
    public static FootballMatchWinner Decide(int homeScore, int awayScore)
    {
        if (homeScore < 0 || awayScore < 0) throw new DomainException("Football scores cannot be negative.");
        if (homeScore > awayScore) return FootballMatchWinner.Home;
        if (homeScore < awayScore) return FootballMatchWinner.Away;
        return FootballMatchWinner.Draw;
    }
}

public static class FootballMatchCopy
{
    public static string EventTitle(string homeTeam, string awayTeam, string leagueTitle) =>
        LimitTitle($"{homeTeam} vs {awayTeam} — {leagueTitle}");

    public static string EventDescription(string homeTeam, string awayTeam, string leagueTitle, DateTimeOffset kickoff) =>
        $"Автоматический футбольный матч {homeTeam} — {awayTeam} ({leagueTitle}). Начало {FormatUtc(kickoff)}. " +
        "Ровно один из трёх исходов (хозяева / ничья / гости) разрешается как «да».";

    public static string MarketTitle(FootballMatchWinner variant, string homeTeam, string awayTeam) => LimitTitle(variant switch
    {
        FootballMatchWinner.Home => $"Победит ли {homeTeam} в матче с {awayTeam}?",
        FootballMatchWinner.Draw => $"Закончится ли матч {homeTeam} — {awayTeam} вничью?",
        FootballMatchWinner.Away => $"Победит ли {awayTeam} в матче с {homeTeam}?",
        _ => throw new DomainException("Unknown football-match variant.")
    });

    private static string LimitTitle(string text)
    {
        if (text.Length <= 200) return text;
        var length = char.IsHighSurrogate(text[198]) ? 198 : 199;
        return text[..length] + "…";
    }

    public static string MarketRules(FootballMatchWinner variant, string homeTeam, string awayTeam, string leagueTitle,
        DateTimeOffset kickoff, DateTimeOffset tradingClosesAt, DateTimeOffset expectedResolutionAt,
        FootballProbabilitySource probabilitySource)
    {
        var winner = variant switch
        {
            FootballMatchWinner.Home => $"{homeTeam} побеждает в основное время",
            FootballMatchWinner.Draw => "матч заканчивается вничью в основное время",
            FootballMatchWinner.Away => $"{awayTeam} побеждает в основное время",
            _ => throw new DomainException("Unknown football-match variant.")
        };
        var probabilityNote = probabilitySource == FootballProbabilitySource.ConsensusOdds
            ? "Начальная вероятность взята из консенсуса коэффициентов h2h The Odds API и заморожена."
            : "Начальная вероятность — запасное распределение 40/20/40, потому что пригодные коэффициенты h2h отсутствовали.";
        return
            $"Вопрос: {winner}? Лига: {leagueTitle}. Приём ставок до {FormatUtc(tradingClosesAt)} " +
            $"(kickoff {FormatUtc(kickoff)}). Разрешение не раньше {FormatUtc(expectedResolutionAt)} " +
            "по счёту за 90 минут с компенсированным временем. Дополнительное время и пенальти исключены. " +
            "Если источник не указывает счёт за 90 минут или результат недоступен, два разных администратора " +
            "проверяют официальный протокол для всех трёх рынков. HOME — победа хозяев, DRAW — ничья, AWAY — победа гостей. " +
            "Недоступность, таймаут, порча данных, несовпадение идентичности или расхождение подтверждений " +
            $"остаются повторяемыми и никогда не выбирают победителя автоматически. {probabilityNote} " +
            "После публикации команды, время, лига, тип рынка и исходы не изменяются.";
    }

    public static string OutcomeTitle(bool yes) => yes ? "Да" : "Нет";

    private static string FormatUtc(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);
}
