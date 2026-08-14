import Link from "next/link";
import { ArrowRight, Clock3, Flame, ShieldCheck, Sparkles, TrendingUp } from "lucide-react";
import { HomeDiscovery } from "@/components/home-discovery";
import { MarketTradingStatus, OpenMarketsCount } from "@/components/market-trading-status";
import { UserAvatar } from "@/components/user-avatar";
import { formatCompactPoints, formatContractPrice, formatSignedPoints } from "@/lib/format";
import { isLiveApiConfigured, predictionMarketApi } from "@/lib/api";
import { brandName } from "@/lib/brand";
import { localeTag, pick } from "@/lib/locale";
import { getServerLocale } from "@/lib/server-locale";

export const dynamic = "force-dynamic";

export default async function HomePage() {
  const locale = await getServerLocale();
  const data = await predictionMarketApi.getHome();
  const featuredMarket = data.markets[0];

  return (
    <>
      <section className="hero shell">
        <div className="hero-copy">
          <span className="hero-label"><span className="live-ping" /> {isLiveApiConfigured ? pick(locale, "Live-стакан и сделки — внутри каждого рынка", "Live order book and trades inside every market") : pick(locale, "Закрытый пилот · демонстрационные данные", "Closed pilot · demo data")}</span>
          <h1>{pick(locale, "Выше или ниже", "Higher or lower")}<br /><em>{pick(locale, "к концу периода?", "by period end?")}</em></h1>
          <p>{pick(locale, `${brandName} — автоматические рынки криптовалют, Forex, CFD, экономических релизов и природных событий. Цена контракта показывает оценку участников, а результат подтверждается по опубликованному источнику данных.`, `${brandName} offers automatic cryptocurrency, Forex, CFD, economic-release, and natural-event markets. Contract prices reflect participants’ estimates, and outcomes are verified against the published data source.`)}</p>
          <div className="hero-actions">
            <Link className="button button-primary" href={featuredMarket ? `/markets/id/${featuredMarket.id}` : "/register"}>
              {pick(locale, "Открыть ближайший рынок", "Open the nearest market")} <ArrowRight size={18} />
            </Link>
            <Link className="button button-ghost" href="/register">{pick(locale, "Получить 10 000 VUSD", "Get 10,000 VUSD")}</Link>
          </div>
          <div className="trust-row">
            <span><ShieldCheck size={16} /> {pick(locale, "VUSD · без денежной стоимости", "VUSD · No cash value")}</span>
            <span><TrendingUp size={16} /> {pick(locale, "Сделки между участниками", "Participant-to-participant trading")}</span>
          </div>
        </div>

        {featuredMarket ? <div className="hero-market" aria-label={pick(locale, "Главный рынок", "Featured market")}>
          <div className="hero-market-glow" />
          <div className="hero-card-header">
            <span><Sparkles size={15} /> {pick(locale, "ближайшее окно", "nearest window")}</span>
            <span className="open-label"><MarketTradingStatus market={featuredMarket} /></span>
          </div>
          <p className="hero-card-kicker">{featuredMarket.eyebrow}</p>
          <h2>{featuredMarket.title}</h2>
          <div className="hero-outcomes">
            {featuredMarket.outcomes.map((outcome) => (
              <Link href={`/markets/id/${featuredMarket.id}`} key={outcome.id} className="hero-outcome-row">
                <span className="hero-outcome-label"><i style={{ background: outcome.color }} />{outcome.shortLabel}</span>
                <span className="probability-track"><i style={{ width: `${outcome.probability}%`, background: outcome.color }} /></span>
                <strong>{outcome.probability.toLocaleString(localeTag(locale))}% <small>{formatContractPrice(outcome.probability / 100, locale)}</small></strong>
              </Link>
            ))}
          </div>
          <div className="hero-market-footer">
            <div><span>{pick(locale, "Объём", "Volume")}</span><strong>{formatCompactPoints(featuredMarket.volume, locale)}</strong></div>
            <div title={pick(locale, "Пользователи, подавшие заявку", "Users who submitted an order")}><span>{pick(locale, "Участников", "Participants")}</span><strong>{featuredMarket.traders.toLocaleString(localeTag(locale))}</strong></div>
            <Link href={`/markets/id/${featuredMarket.id}`} aria-label={pick(locale, "Перейти к главному рынку", "Open featured market")}><ArrowRight /></Link>
          </div>
        </div> : <div className="hero-market hero-market-empty" aria-label={pick(locale, "Рынки готовятся", "Markets are being prepared")}><span className="section-kicker">{pick(locale, "Каталог обновляется", "Catalog updating")}</span><h2>{pick(locale, "Первый рынок появится здесь после публикации.", "The first market will appear here after publication.")}</h2><p>{pick(locale, "Администратор ещё готовит книгу заявок.", "The order book is still being prepared.")}</p></div>}
      </section>

      <section className="market-pulse" aria-label={pick(locale, `Текущие оценки ${brandName}`, `Current ${brandName} estimates`)}>
        <div className="shell pulse-inner">
          <span className="pulse-title"><Flame size={17} /> {pick(locale, `Сейчас в ${brandName}`, `Now on ${brandName}`)}</span>
          <div className="pulse-items">
            {data.pulse.map((item) => (
              <Link href={`/markets/id/${item.id}`} key={item.id}>
                <span>{item.label}</span>
                <strong>{item.value.toLocaleString(localeTag(locale))}%</strong>
                {item.change === null
                  ? <em>{pick(locale, "24ч", "24h")} · —</em>
                  : <em className={item.change >= 0 ? "positive" : "negative"}>{item.change > 0 ? "+" : ""}{new Intl.NumberFormat(localeTag(locale), { minimumFractionDigits: 1, maximumFractionDigits: 1 }).format(item.change)}</em>}
              </Link>
            ))}
          </div>
        </div>
      </section>

      <section className="shell onboarding-strip" aria-labelledby="onboarding-title">
        <div><span className="section-kicker">{pick(locale, "Как это работает", "How it works")}</span><h2 id="onboarding-title">{pick(locale, "Заявка — ещё не сделка", "An order is not a trade yet")}</h2></div>
        <ol>
          <li><span>01</span><div><strong>{pick(locale, "Выберите исход", "Choose an outcome")}</strong><p>{pick(locale, "«Да» выигрывает, только если итоговая цена строго выше зафиксированной цены открытия; равенство означает «Нет».", "Yes wins only when the final price is strictly above the frozen opening price; a tie means No.")}</p></div></li>
          <li><span>02</span><div><strong>{pick(locale, "Подтвердите цену", "Confirm the price")}</strong><p>{pick(locale, "Покупка идёт от лучшей заявки. Защита цены ограничивает максимальное списание.", "A purchase uses the best available order. Price protection caps the maximum debit.")}</p></div></li>
          <li><span>03</span><div><strong>{pick(locale, "Дождитесь исполнения", "Wait for execution")}</strong><p>{pick(locale, "Заявка может исполниться полностью, частично или не исполниться. Позиция появляется только после сделки.", "An order may fill fully, partially, or not at all. A position appears only after a trade.")}</p></div></li>
        </ol>
        <div className="onboarding-payout"><Clock3 size={18} /><span><strong>{pick(locale, "1 контракт → 1 VUSD при победе", "1 winning contract → 1 VUSD")}</strong><small>{pick(locale, "Комиссия пилота: 0 VUSD", "Pilot fee: 0 VUSD")}</small></span></div>
      </section>

      <div className="shell home-layout">
        <HomeDiscovery categories={data.categories} markets={data.markets} events={data.events} />

        <aside className="home-sidebar" aria-label={pick(locale, "Сводка сообщества", "Community summary")}>
          <section className="sidebar-panel stats-panel">
            <span className="section-kicker">{pick(locale, `Сегодня в ${brandName}`, `Today on ${brandName}`)}</span>
            <div className="platform-stat"><span>{pick(locale, "Объём за 24 часа", "24-hour volume")}</span><strong>{data.platformStats.volume24h === null ? pick(locale, "Нет данных", "No data") : formatCompactPoints(data.platformStats.volume24h, locale)}</strong></div>
            <div className="platform-stat"><span>{pick(locale, "Открытых рынков", "Open markets")}</span><strong><OpenMarketsCount markets={data.markets} /></strong></div>
            <div className="platform-stat"><span>{pick(locale, "Сейчас онлайн", "Online now")}</span><strong className={data.platformStats.tradersOnline === null ? undefined : "online-stat"}>{data.platformStats.tradersOnline === null ? pick(locale, "Нет данных", "No data") : <><i />{data.platformStats.tradersOnline.toLocaleString(localeTag(locale))}</>}</strong></div>
          </section>

          <section className="sidebar-panel compact-leaderboard">
            <div className="sidebar-panel-heading">
              <div><span className="section-kicker">{pick(locale, "Демо-сезон", "Demo season")}</span><h2>{data.leaderboard.length ? pick(locale, "Лидеры недели", "Weekly leaders") : pick(locale, "Рейтинг формируется", "Leaderboard forming")}</h2></div>
              <Link href="/leaderboard">{pick(locale, "Все", "All")}</Link>
            </div>
            <ol>
              {data.leaderboard.map((entry) => (
                <li key={entry.handle}>
                  <span className="rank-number">{entry.rank.toLocaleString(localeTag(locale))}</span>
                  <UserAvatar initials={entry.initials} imageUrl={entry.avatarUrl} size="sm" accent={entry.rank === 2 ? "blue" : entry.rank === 3 ? "orange" : "lime"} />
                  <Link href={`/u/${entry.handle}`}><strong>{entry.displayName}</strong><span>@{entry.handle}</span></Link>
                  <em>{formatSignedPoints(entry.score, locale)}</em>
                </li>
              ))}
            </ol>
            {!data.leaderboard.length && <p className="compact-empty-copy">{pick(locale, "Первые участники появятся после расчёта рынков.", "The first participants will appear after markets settle.")}</p>}
          </section>

          <section className="sidebar-panel principle-panel">
            <span className="principle-number">01</span>
            <h2>{pick(locale, "Цена — это мнение, которое можно проверить.", "A price is an opinion you can test.")}</h2>
            <p>{pick(locale, "Контракт по 0,64 VUSD означает рыночную оценку около 64%. Это мнение участников, а не гарантия результата.", "A contract at 0.64 VUSD implies a market estimate of about 64%. It is participants’ opinion, not a guaranteed outcome.")}</p>
            <Link href="/register">{pick(locale, "Как начать", "How to start")} <ArrowRight size={16} /></Link>
          </section>
        </aside>
      </div>
    </>
  );
}
