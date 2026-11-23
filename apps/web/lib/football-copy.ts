export type FootballLocale = "ru" | "en";

export type FootballMatchWinner = "Home" | "Draw" | "Away";
export type FootballProbabilitySource = "ConsensusOdds" | "Fallback";

/**
 * Structured facts the API reports for one Home/Draw/Away variant. Copy is composed from these values rather
 * than parsed out of the authored Russian title, so both languages stay correct as the wording evolves.
 */
export type FootballMatchFacts = {
  variant: FootballMatchWinner;
  sportKey: string;
  leagueTitleEn: string;
  leagueTitleRu: string;
  homeTeam: string;
  awayTeam: string;
  commenceTime: string;
  externalEventId: string;
  probabilitySource: FootballProbabilitySource;
  homeScore: number | null;
  awayScore: number | null;
  result: FootballMatchWinner | null;
};

const RU_SHORT_MONTHS = ["янв", "фев", "мар", "апр", "май", "июн", "июл", "авг", "сен", "окт", "ноя", "дек"];
const EN_SHORT_MONTHS = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

export function footballLeagueTitle(facts: Pick<FootballMatchFacts, "leagueTitleEn" | "leagueTitleRu">, locale: FootballLocale): string {
  return locale === "en" ? facts.leagueTitleEn : facts.leagueTitleRu;
}

export function formatFootballKickoff(commenceTime: string, locale: FootballLocale): string {
  const parsed = new Date(commenceTime);
  if (Number.isNaN(parsed.getTime())) return commenceTime;
  const day = parsed.getUTCDate();
  const month = (locale === "en" ? EN_SHORT_MONTHS : RU_SHORT_MONTHS)[parsed.getUTCMonth()];
  const hours = String(parsed.getUTCHours()).padStart(2, "0");
  const minutes = String(parsed.getUTCMinutes()).padStart(2, "0");
  return `${day} ${month} ${parsed.getUTCFullYear()} ${hours}:${minutes} UTC`;
}

export function footballVariantLabel(variant: FootballMatchWinner, locale: FootballLocale): string {
  if (locale === "en") {
    return variant === "Home" ? "Home" : variant === "Draw" ? "Draw" : "Away";
  }
  return variant === "Home" ? "Хозяева" : variant === "Draw" ? "Ничья" : "Гости";
}

export function footballTitle(facts: FootballMatchFacts, locale: FootballLocale): string {
  if (locale === "en") {
    if (facts.variant === "Home") return `Will ${facts.homeTeam} beat ${facts.awayTeam}?`;
    if (facts.variant === "Draw") return `Will ${facts.homeTeam} vs ${facts.awayTeam} end in a draw?`;
    return `Will ${facts.awayTeam} beat ${facts.homeTeam}?`;
  }
  if (facts.variant === "Home") return `Победит ли ${facts.homeTeam} в матче с ${facts.awayTeam}?`;
  if (facts.variant === "Draw") return `Закончится ли матч ${facts.homeTeam} — ${facts.awayTeam} вничью?`;
  return `Победит ли ${facts.awayTeam} в матче с ${facts.homeTeam}?`;
}

export function footballFamilyEyebrow(locale: FootballLocale): string {
  return locale === "en" ? "Match winner" : "Победитель матча";
}

export function footballEyebrow(facts: FootballMatchFacts, locale: FootballLocale): string {
  return `${footballFamilyEyebrow(locale)} · ${footballVariantLabel(facts.variant, locale)}`;
}

export function footballEventTitle(facts: FootballMatchFacts, locale: FootballLocale): string {
  return `${facts.homeTeam} vs ${facts.awayTeam} — ${footballLeagueTitle(facts, locale)}`;
}

/**
 * The row label inside a grouped event. The event heading already names the fixture, so the row only states
 * this variant's Yes condition.
 */
export function footballRowLabel(facts: FootballMatchFacts, locale: FootballLocale): string {
  if (locale === "en") {
    if (facts.variant === "Home") return `${facts.homeTeam} win`;
    if (facts.variant === "Draw") return "Draw";
    return `${facts.awayTeam} win`;
  }
  if (facts.variant === "Home") return `Победа ${facts.homeTeam}`;
  if (facts.variant === "Draw") return "Ничья";
  return `Победа ${facts.awayTeam}`;
}

export function footballDescription(facts: FootballMatchFacts, locale: FootballLocale): string {
  const league = footballLeagueTitle(facts, locale);
  const kickoff = formatFootballKickoff(facts.commenceTime, locale);
  return locale === "en"
    ? `${facts.homeTeam} vs ${facts.awayTeam} (${league}) kicks off ${kickoff}. Exactly one of the three outcomes (home / draw / away) settles as Yes after full time.`
    : `${facts.homeTeam} — ${facts.awayTeam} (${league}). Начало ${kickoff}. Ровно один из трёх исходов (хозяева / ничья / гости) разрешается как «да» после основного времени.`;
}

export function localizedFootballEventDescription(
  facts: FootballMatchFacts | null | undefined,
  authoredDescription: string | null,
  locale: FootballLocale,
): string | null {
  return facts ? footballDescription(facts, locale) : authoredDescription;
}

export function footballRules(
  facts: FootballMatchFacts,
  tradingClosesAt: string | null | undefined,
  expectedResolutionAt: string | null | undefined,
  locale: FootballLocale,
): string[] {
  const league = footballLeagueTitle(facts, locale);
  const kickoff = formatFootballKickoff(facts.commenceTime, locale);
  const bettingEnds = tradingClosesAt ? formatFootballKickoff(tradingClosesAt, locale) : kickoff;
  const resolutionAt = expectedResolutionAt ? formatFootballKickoff(expectedResolutionAt, locale) : kickoff;
  const winner = facts.variant === "Home"
    ? facts.homeTeam
    : facts.variant === "Away"
      ? facts.awayTeam
      : null;
  const probabilityNote = facts.probabilitySource === "ConsensusOdds"
    ? (locale === "en"
      ? "The opening Yes probability is the frozen consensus of The Odds API h2h prices."
      : "Начальная вероятность взята из консенсуса коэффициентов h2h The Odds API и заморожена.")
    : (locale === "en"
      ? "The opening Yes probability is the documented 40/20/40 fallback because usable h2h prices were missing."
      : "Начальная вероятность — запасное распределение 40/20/40, потому что пригодные коэффициенты h2h отсутствовали.");
  if (locale === "en") {
    const condition = winner
      ? `Yes wins when ${winner} wins in regular time.`
      : "Yes wins when the match ends in a draw in regular time.";
    return [
      `Fixture: ${facts.homeTeam} vs ${facts.awayTeam}. League: ${league}. Kickoff ${kickoff}.`,
      condition,
      "HOME is a home win, DRAW is a draw, AWAY is an away win. Extra time and penalties are ignored. Score equality belongs to DRAW.",
      `Order acceptance ends ${bettingEnds}. The market closes at kickoff.`,
      `Resolution starts at or after ${resolutionAt}. Automatic resolution requires two matching readings from a source that explicitly reports regular time.`,
      "The live Odds API supplies only the overall score. For all three markets, two different administrators verify the official match report and record the score after 90 minutes including stoppage time. The same procedure applies when the provider removes the score.",
      "Exactly one of the three variants settles as Yes.",
      "Timeout, missing data, a malformed payload, an identity mismatch or a confirmation disagreement stays retryable and never selects a winner.",
      probabilityNote,
      "After publication the teams, kickoff, league, market type and outcomes do not change.",
    ];
  }
  const condition = winner
    ? `«Да» побеждает, если ${winner} побеждает в основное время.`
    : "«Да» побеждает, если матч заканчивается вничью в основное время.";
  return [
    `Матч: ${facts.homeTeam} — ${facts.awayTeam}. Лига: ${league}. Начало ${kickoff}.`,
    condition,
    "HOME — победа хозяев, DRAW — ничья, AWAY — победа гостей. Дополнительное время и пенальти не учитываются. Равенство счёта принадлежит DRAW.",
    `Приём заявок прекращается ${bettingEnds}. Рынок закрывается в момент начала матча.`,
    `Определение исхода возможно с ${resolutionAt}. Для автоматического решения источник должен отдельно указать счёт основного времени в двух совпавших наблюдениях.`,
    "Действующий The Odds API сообщает только итоговый счёт. Для всех трёх рынков два разных администратора проверяют официальный протокол и указывают счёт за 90 минут с компенсированным временем. Тот же порядок действует, если источник убрал результат.",
    "Ровно один из трёх исходов получает «Да».",
    "Таймаут, отсутствие данных, порча payload, несовпадение идентичности или расхождение подтверждений остаются повторяемыми и никогда не выбирают победителя.",
    probabilityNote,
    "После публикации команды, время, лига, тип рынка и исходы не изменяются.",
  ];
}

export function footballScoreLabel(facts: FootballMatchFacts, locale: FootballLocale): string | null {
  if (facts.homeScore === null || facts.awayScore === null || !facts.result) return null;
  const winner = facts.result === "Home"
    ? facts.homeTeam
    : facts.result === "Away"
      ? facts.awayTeam
      : locale === "en" ? "Draw" : "Ничья";
  return locale === "en"
    ? `Recorded score ${facts.homeScore}–${facts.awayScore} — ${winner}`
    : `Зафиксированный счёт ${facts.homeScore}:${facts.awayScore} — ${winner}`;
}

export function footballScoreEvidence(
  facts: FootballMatchFacts,
  locale: FootballLocale,
): { label: string; value: string } | null {
  const value = footballScoreLabel(facts, locale);
  return value ? {
    label: locale === "en" ? "Confirmed score" : "Подтверждённый счёт",
    value,
  } : null;
}
