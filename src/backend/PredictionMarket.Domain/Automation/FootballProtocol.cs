using PredictionMarket.Domain.Common;
using System.Text.Json;

namespace PredictionMarket.Domain.Automation;

public sealed class FootballProtocol
{
    private FootballProtocol() { }

    public Guid Id { get; private set; }
    public Guid MatchId { get; private set; }
    public Guid? IncidentId { get; private set; }
    public int HomeScore { get; private set; }
    public int AwayScore { get; private set; }
    public string SourceUrl { get; private set; } = "";
    public Guid ProposedBy { get; private set; }
    public DateTimeOffset ProposedAt { get; private set; }
    public Guid? ConfirmedBy { get; private set; }
    public DateTimeOffset? ConfirmedAt { get; private set; }
    public DateTimeOffset? SupersededAt { get; private set; }

    public static bool HasRegulationScope(string evidenceJson)
    {
        try
        {
            using var document = JsonDocument.Parse(evidenceJson);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("Scope", out var scope) && scope.ValueKind == JsonValueKind.String &&
                scope.GetString() == "regulation-time";
        }
        catch (JsonException) { return false; }
    }

    public static Guid? ReadApprovedProtocol(string evidenceJson)
    {
        if (!HasRegulationScope(evidenceJson)) return null;
        using var document = JsonDocument.Parse(evidenceJson);
        return document.RootElement.TryGetProperty("OfficialProtocol", out var value) &&
            value.ValueKind == JsonValueKind.String && value.TryGetGuid(out var id) ? id : null;
    }

    public static FootballProtocol Propose(Guid matchId, int homeScore, int awayScore, string? sourceUrl, Guid actor, DateTimeOffset now,
        Guid? incidentId = null)
    {
        if (homeScore is < 0 or > 99 || awayScore is < 0 or > 99 || sourceUrl is not { Length: > 0 and <= 500 } ||
            !Uri.TryCreate(sourceUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length > 0)
            throw new DomainException("invalid_football_protocol");
        return new() { Id = Guid.NewGuid(), MatchId = matchId, IncidentId = incidentId, HomeScore = homeScore, AwayScore = awayScore,
            SourceUrl = sourceUrl.Trim(), ProposedBy = actor, ProposedAt = now };
    }

    public void Supersede(DateTimeOffset now)
    {
        if (ConfirmedAt.HasValue) throw new DomainException("football_protocol_closed");
        SupersededAt ??= now;
    }

    public void Confirm(Guid actor, DateTimeOffset now)
    {
        if (actor == ProposedBy) throw new DomainException("second_admin_required");
        if (SupersededAt.HasValue || ConfirmedAt.HasValue) throw new DomainException("football_protocol_closed");
        ConfirmedBy = actor;
        ConfirmedAt = now;
    }
}
