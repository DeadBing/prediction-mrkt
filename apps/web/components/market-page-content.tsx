import { SiteLink as Link } from "@/components/site-link";
import { ArrowLeft, CalendarClock, ChevronRight, CircleDollarSign, Clock3, ShieldCheck, UsersRound } from "lucide-react";
import { formatCompactPoints, formatContractPrice } from "@/lib/format";
import { localeTag, pick } from "@/lib/locale";
import { displayResolutionDecision } from "@/lib/outcome-copy";
import { formatStrikePrice } from "@/lib/price-direction-copy";
import { getServerLocale } from "@/lib/server-locale";
import { economicReleaseActualEvidence } from "@/lib/economic-release-copy";
import { footballScoreEvidence } from "@/lib/football-copy";
import { naturalConditionMetBadge, naturalConditionMetNote, naturalEvidence } from "@/lib/natural-copy";
import { isChallengeWindowOpen } from "@/lib/settled-display";
import type { MarketDetail, MarketStatus } from "@/lib/types";
import { LocalDateInterval, LocalDateTime } from "./local-date-time";
import { MarketWorkspace } from "./market-workspace";
import { MarketTradingStatus } from "./market-trading-status";
import { DisputeWorkflow } from "./dispute-workflow";

function evidenceLink(url?: string | null): string | null {
  if (!url) return null;
  try {
    const parsed = new URL(url);
    return ["https:", "http:"].includes(parsed.protocol) && !parsed.username && !parsed.password ? parsed.href : null;
  } catch { return null; }
}

export async function MarketPageContent({ market, liveMode, initialOutcomeId }: {
  market: MarketDetail;
  liveMode: boolean;
  initialOutcomeId?: string;
}) {
  const locale = await getServerLocale();
  const sourceUrl = evidenceLink(market.resolution?.sourceUrl);
  const marketStatusLabels: Record<MarketStatus, string> = {
    draft: pick(locale, "Черновик", "Draft"),
    scheduled: pick(locale, "Торги запланированы", "Trading scheduled"),
    open: pick(locale, "Рынок активен", "Market active"),
    suspended: pick(locale, "Торги приостановлены", "Trading suspended"),
    closing: pick(locale, "Приём заявок завершён", "Order entry ended"),
    closed: pick(locale, "Рынок закрыт", "Market closed"),
    resolving: pick(locale, "Результат проверяется", "Outcome under review"),
    settling: pick(locale, "Идёт расчёт", "Settlement in progress"),
    settled: pick(locale, "Рынок рассчитан", "Market settled"),
    cancelled: pick(locale, "Рынок отменён", "Market cancelled"),
  };
  const resolution = market.resolution;
  const winningOutcome = resolution?.winningOutcomeId ? market.outcomes.find((outcome) => outcome.id === resolution.winningOutcomeId) : null;
  const evidenceValue = (...keys: string[]) => {
    for (const key of keys) {
      const value = resolution?.evidence[key];
      if (typeof value === "string" || typeof value === "number") return String(value);
    }
    return null;
  };
  const evidenceOpen = evidenceValue("Open", "open");
  const evidenceClose = evidenceValue("Close", "close");
  const evidenceDecision = evidenceValue("Decision", "decision");
  const sourceName = evidenceValue("sourceName", "SourceName");
  const reviewerNote = evidenceValue("note", "Note");
  const economicActualEvidence = market.economicRelease
    ? economicReleaseActualEvidence(market.economicRelease, locale)
    : null;
  const naturalActualEvidence = naturalEvidence(market.naturalEarthquake, market.naturalWeather, locale);
  const footballActualEvidence = market.footballMatch
    ? footballScoreEvidence(market.footballMatch, locale)
    : null;
  const conditionMetBadge = naturalConditionMetBadge(market.naturalEarthquake, locale);
  const conditionMetNote = naturalConditionMetNote(market.naturalEarthquake, locale);
  const automaticKind = market.kind === "price_direction"
    || market.kind === "economic_release"
    || market.kind === "natural_earthquake"
    || market.kind === "natural_weather"
    || market.kind === "football_match";
  const observationKnown = market.observationStartsAt !== null && market.observationEndsAt !== null;
  const terminal = market.status === "settled" || market.status === "cancelled";
  const revisionLabel = resolution?.correctionKind === "Reaffirmation"
    ? pick(locale, "Повторно подтверждённый результат", "Reaffirmed result")
    : pick(locale, "Исправленный результат", "Corrected result");
  const challengeEndsAt = resolution?.confirmedAt && market.challengeWindowMinutes !== null
    ? new Date(Date.parse(resolution.confirmedAt) + market.challengeWindowMinutes * 60_000).toISOString()
    : null;
  const challengeOpen = isChallengeWindowOpen(resolution?.confirmedAt, market.challengeWindowMinutes);
  const frozenStrike = typeof market.strikePrice === "number" && market.strikePrice > 0
    ? formatStrikePrice(market.strikePrice, locale)
    : null;
  const statusLabel = market.status === "resolving" && challengeOpen
    ? pick(locale, "Окно оспаривания", "Challenge window")
    : marketStatusLabels[market.status];

  return (
    <div className="shell market-page">
      <nav className="breadcrumbs" aria-label={pick(locale, "Хлебные крошки", "Breadcrumbs")}>
        <Link href="/"><ArrowLeft size={15} /> {pick(locale, "Все рынки", "All markets")}</Link>
        <ChevronRight size={14} aria-hidden="true" />
        <span>{market.eventTitle}</span>
      </nav>

      <header className="market-header">
        <div className="market-header-main">
          <div className="market-status-row">
            <span className={`market-status ${market.status}`}><i />{market.status === "open"
              ? <MarketTradingStatus market={market} />
              : statusLabel}</span>
            {automaticKind && <span className="auto-market-label">{pick(locale, "Автоматическое разрешение", "Automatic resolution")}</span>}
            {conditionMetBadge && <span className="condition-met-chip">{conditionMetBadge}</span>}
          </div>
          <h1>{market.title}</h1>
          <p>{market.description}</p>
          {conditionMetNote && <p className="condition-met-note">{conditionMetNote}</p>}
        </div>
      </header>

      <div className="market-meta-strip">
        <div><CircleDollarSign size={18} /><span>{pick(locale, "Объём сделок", "Trading volume")}<strong>{formatCompactPoints(market.volume, locale)}</strong></span></div>
        <div title={pick(locale, "Пользователи, подавшие заявку", "Users who submitted an order")}><UsersRound size={18} /><span>{pick(locale, "Участников", "Participants")}<strong>{market.traders.toLocaleString(localeTag(locale))}</strong></span></div>
        <div><ShieldCheck size={18} /><span>{pick(locale, "Ликвидность", "Liquidity")}<strong>{formatCompactPoints(market.liquidity, locale)}</strong></span></div>
        <div><CalendarClock size={18} /><span>{market.status === "scheduled" ? pick(locale, "Торги откроются", "Trading opens") : pick(locale, "Торговля до", "Trading until")}<strong><LocalDateTime value={market.status === "scheduled" ? market.opensAt : (market.tradingClosesAt ?? market.closesAt)} /></strong></span></div>
      </div>

      <section className="market-contract-summary" aria-label={pick(locale, "Что именно торгуется", "What is being traded")}>
        <div><Clock3 size={19} /><span>{pick(locale, "Период результата", "Outcome period")}{observationKnown ? <><strong><LocalDateInterval start={market.observationStartsAt!} end={market.observationEndsAt!} /></strong><small>{pick(locale, "Время показано в часовом поясе вашего браузера.", "Times are shown in your browser’s time zone.")}</small></> : <><strong>{pick(locale, "Зафиксирован в правилах рынка", "Fixed in the market rules")}</strong><small>{pick(locale, "API не передал отдельный структурированный интервал; ориентируйтесь на опубликованные условия.", "The API did not provide a structured interval; refer to the published rules.")}</small></>}</span></div>
        <div><ShieldCheck size={19} /><span>{pick(locale, "Как работает контракт", "How the contract works")}<strong>{pick(locale, "Победитель = 1 VUSD, проигравший = 0", "Winner = 1 VUSD, loser = 0")}</strong><small>{pick(locale, "Пример, не котировка этого рынка: цена 0,62 VUSD читается как чужая оценка около 62%.", "Example, not this market’s quote: a price of 0.62 VUSD reads as someone else’s estimate of about 62%.")}</small></span></div>
        <div><CircleDollarSign size={19} /><span>{pick(locale, "Что такое VUSD", "What is VUSD?")}<strong>{pick(locale, "Виртуальный баланс · без денежной стоимости", "Virtual balance · No cash value")}</strong><small>{pick(locale, "VUSD нельзя купить, вывести, обменять или конвертировать в деньги.", "VUSD cannot be bought, withdrawn, exchanged, or converted into money.")}</small></span></div>
      </section>

      <MarketWorkspace key={market.id} market={market} liveMode={liveMode} initialOutcomeId={initialOutcomeId} />

      <div className="market-info-grid">
        <section className="rules-panel">
          <span className="section-kicker">{pick(locale, "Условия", "Rules")}</span>
          <h2>{pick(locale, "Как разрешится рынок", "How the market resolves")}</h2>
          {market.rules.length > 0 ? <ol>
            {market.rules.map((rule, index) => <li key={rule}><span>{String(index + 1).padStart(2, "0")}</span><p>{rule}</p></li>)}
          </ol> : <p className="rules-unavailable">{pick(locale, "Правила рынка не были переданы API. Торговля должна оставаться закрытой до их публикации.", "The API did not provide market rules. Trading must remain closed until they are published.")}</p>}
        </section>
        <aside className={`resolution-panel ${resolution ? "has-result" : ""}`}>
          {resolution ? <>
            <span className="section-kicker">{terminal ? pick(locale, "Финальный результат", "Final result") : pick(locale, "Предварительный результат", "Preliminary result")}</span>
            {resolution.revisionNumber > 1 && <span className="resolution-revision-badge">{revisionLabel} · v{resolution.revisionNumber}</span>}
            {resolution.disputeStatus && <span className="resolution-dispute-badge">{terminal
              ? pick(locale, "Спор о результате рассматривается", "Result under review")
              : pick(locale, "Спор рассматривается — выплата приостановлена", "Dispute under review — payout paused")}</span>}
            <h2>{winningOutcome ? pick(locale, `Победил исход «${winningOutcome.label}»`, `${winningOutcome.label} won`) : pick(locale, "Нейтральный расчёт рынка", "Neutral market settlement")}</h2>
            <p>{resolution.method === "Void" ? pick(locale, "Результат нельзя было надёжно определить: полный 1 VUSD делится между исходами по опубликованному правилу.", "The outcome could not be determined reliably: the full 1 VUSD is split between outcomes according to the published rule.") : pick(locale, `Решение получено из ${market.sourceLabel} и сохранено вместе с доказательствами.`, `The result was obtained from ${market.sourceLabel} and stored with its evidence.`)}</p>
            {(sourceName || reviewerNote || economicActualEvidence || naturalActualEvidence || footballActualEvidence || frozenStrike || evidenceOpen || evidenceClose || evidenceDecision) && <dl className="resolution-evidence">
              {sourceName && <div><dt>{pick(locale, "Источник решения", "Decision source")}</dt><dd>{sourceName}</dd></div>}
              {reviewerNote && <div><dt>{pick(locale, "Обоснование", "Rationale")}</dt><dd>{reviewerNote}</dd></div>}
              {economicActualEvidence && <div><dt>{economicActualEvidence.label}</dt><dd>{economicActualEvidence.value}</dd></div>}
              {naturalActualEvidence && <div><dt>{naturalActualEvidence.label}</dt><dd>{naturalActualEvidence.value}</dd></div>}
              {footballActualEvidence && <div><dt>{footballActualEvidence.label}</dt><dd>{footballActualEvidence.value}</dd></div>}
              {frozenStrike && <div><dt>{pick(locale, "Зафиксированный страйк", "Frozen strike")}</dt><dd>{frozenStrike}</dd></div>}
              {evidenceOpen && <div><dt>{pick(locale, "Open свечи источника", "Source candle Open")}</dt><dd>{evidenceOpen}</dd></div>}
              {evidenceClose && <div><dt>{pick(locale, "Закрытие", "Close")}</dt><dd>{evidenceClose}</dd></div>}
              {evidenceDecision && <div><dt>{pick(locale, "Правило", "Rule")}</dt><dd>{displayResolutionDecision(evidenceDecision, locale)}</dd></div>}
            </dl>}
            <div className="resolution-payouts">{resolution.payouts.map((payout) => {
              const outcome = market.outcomes.find((item) => item.id === payout.outcomeId);
              return <span key={payout.outcomeId}>{outcome?.shortLabel ?? pick(locale, "Исход", "Outcome")}<strong>{formatContractPrice(payout.payout, locale)}</strong></span>;
            })}</div>
            {resolution.compensatedAt && resolution.compensation > 0 && <p className="resolution-compensation-note">{pick(locale, `Всего доплачено участникам рынка: ${resolution.compensation.toLocaleString(localeTag(locale))} VUSD.`, `Total additionally paid to market participants: ${resolution.compensation.toLocaleString(localeTag(locale))} VUSD.`)}</p>}
            {sourceUrl && <a className="source-contract-label" href={sourceUrl} target="_blank" rel="noreferrer">{pick(locale, "Открыть первичное доказательство", "Open primary evidence")}</a>}
            <div className="resolution-note"><ShieldCheck size={18} /><span>{terminal && resolution.confirmedAt
              ? <>{pick(locale, "Финальный результат подтверждён", "Final result confirmed")} <LocalDateTime value={resolution.confirmedAt} />.</>
              : challengeEndsAt
                ? <>{pick(locale, "Подтверждено", "Confirmed")} <LocalDateTime value={resolution.confirmedAt!} />; {pick(locale, "подать допустимый спор можно до", "an eligible dispute may be filed until")} <LocalDateTime value={challengeEndsAt} />.</>
                : market.challengeWindowMinutes !== null
                  ? <>{pick(locale, "Опубликовано", "Published")} <LocalDateTime value={resolution.proposedAt} />; {pick(locale, `после подтверждения действует окно оспаривания ${market.challengeWindowMinutes.toLocaleString(localeTag(locale))} минут.`, `after confirmation, a ${market.challengeWindowMinutes.toLocaleString(localeTag(locale))}-minute review window applies.`)}</>
                  : <>{pick(locale, "Опубликовано", "Published")} <LocalDateTime value={resolution.proposedAt} />. {pick(locale, "Порядок проверки указан в правилах рынка.", "The review process is described in the market rules.")}</>}</span></div>
            <DisputeWorkflow marketId={market.id} enabled={liveMode && !terminal && Boolean(challengeEndsAt)} />
          </> : <>
            <span className="section-kicker">{pick(locale, "Источник истины", "Source of truth")}</span>
            <h2>{market.sourceLabel}</h2>
            {frozenStrike && <dl className="resolution-evidence"><div><dt>{pick(locale, "Зафиксированный страйк", "Frozen strike")}</dt><dd>{frozenStrike}</dd></div></dl>}
            <p>{market.resolvedAt
              ? <>{pick(locale, "После", "After")} <LocalDateTime value={market.resolvedAt} /> {pick(locale, "система ждёт окончательные данные, повторно подтверждает их и публикует доказательства.", "the system waits for final data, verifies it again, and publishes evidence.")}</>
              : pick(locale, "Система применит источник и срок, зафиксированные в опубликованных правилах рынка.", "The system will use the source and deadline fixed in the published market rules.")}</p>
            <strong className="source-contract-label">{market.sourceUrlLabel}</strong>
            <div className="resolution-note"><ShieldCheck size={18} /><span>{market.challengeWindowMinutes !== null
              ? pick(locale, `Правила и источник зафиксированы до торгов. Окно оспаривания — ${market.challengeWindowMinutes.toLocaleString(localeTag(locale))} минут.`, `Rules and source are fixed before trading. Review window: ${market.challengeWindowMinutes.toLocaleString(localeTag(locale))} minutes.`)
              : pick(locale, "Правила и источник зафиксированы до торгов; порядок проверки указан в условиях рынка.", "Rules and source are fixed before trading; the review process is described in the market rules.")}</span></div>
          </>}
        </aside>
      </div>
    </div>
  );
}
