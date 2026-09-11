namespace PredictionMarket.Application.Automation;

/// <summary>MVP competitions. Stored in the league table so coverage can grow without a code change.</summary>
public static class FootballLeagueCatalog
{
    public static readonly IReadOnlyList<FootballLeagueDefinition> Defaults =
    [
        new("soccer_germany_bundesliga", "Bundesliga", "Бундеслига", 10),
        new("soccer_uefa_champs_league", "UEFA Champions League", "Лига чемпионов УЕФА", 20)
    ];
}

public sealed record FootballLeagueDefinition(string SportKey, string TitleEn, string TitleRu, int SortOrder);
