import Link from "next/link";
import { ArrowRight, Clock3, Flame, ShieldCheck, Sparkles, TrendingUp } from "lucide-react";
import { HomeDiscovery } from "@/components/home-discovery";
import { UserAvatar } from "@/components/user-avatar";
import { formatCompactPoints, formatContractPrice, formatSignedPoints } from "@/lib/format";
import { isLiveApiConfigured, predictionMarketApi } from "@/lib/api";

export const dynamic = "force-dynamic";

export default async function HomePage() {
  const data = await predictionMarketApi.getHome();
  const featuredMarket = data.markets[0];

  return (
    <>
      <section className="hero shell">
        <div className="hero-copy">
          <span className="hero-label"><span className="live-ping" /> {isLiveApiConfigured ? "Live-стакан и сделки — внутри каждого рынка" : "Закрытый пилот · демонстрационные данные"}</span>
          <h1>Выше или ниже<br />через <em>час?</em></h1>
          <p>Qanta — часовые рынки BTC/USDT и ETH/USDT. Цена контракта показывает оценку участников, а результат подтверждается окончательной свечой Binance Spot.</p>
          <div className="hero-actions">
            <Link className="button button-primary" href={featuredMarket ? `/markets/id/${featuredMarket.id}` : "/register"}>
              Открыть ближайший рынок <ArrowRight size={18} />
            </Link>
            <Link className="button button-ghost" href="/register">Получить 10 000 VUSD</Link>
          </div>
          <div className="trust-row">
            <span><ShieldCheck size={16} /> VUSD · No cash value</span>
            <span><TrendingUp size={16} /> Сделки между участниками</span>
          </div>
        </div>

        {featuredMarket ? <div className="hero-market" aria-label="Главный рынок">
          <div className="hero-market-glow" />
          <div className="hero-card-header">
            <span><Sparkles size={15} /> ближайшее окно</span>
            <span className="open-label">{featuredMarket.status === "open" ? "торги открыты" : "торги по расписанию"}</span>
          </div>
          <p className="hero-card-kicker">{featuredMarket.eyebrow}</p>
          <h2>{featuredMarket.title}</h2>
          <div className="hero-outcomes">
            {featuredMarket.outcomes.map((outcome) => (
              <Link href={`/markets/id/${featuredMarket.id}`} key={outcome.id} className="hero-outcome-row">
                <span className="hero-outcome-label"><i style={{ background: outcome.color }} />{outcome.shortLabel}</span>
                <span className="probability-track"><i style={{ width: `${outcome.probability}%`, background: outcome.color }} /></span>
                <strong>{outcome.probability}% <small>{formatContractPrice(outcome.probability / 100)}</small></strong>
              </Link>
            ))}
          </div>
          <div className="hero-market-footer">
            <div><span>Объём</span><strong>{formatCompactPoints(featuredMarket.volume)}</strong></div>
            <div><span>Участников</span><strong>{featuredMarket.traders.toLocaleString("ru-RU")}</strong></div>
            <Link href={`/markets/id/${featuredMarket.id}`} aria-label="Перейти к главному рынку"><ArrowRight /></Link>
          </div>
        </div> : <div className="hero-market hero-market-empty" aria-label="Рынки готовятся"><span className="section-kicker">Каталог обновляется</span><h2>Первый рынок появится здесь после публикации.</h2><p>Администратор ещё готовит книгу заявок.</p></div>}
      </section>

      <section className="market-pulse" aria-label="Текущие оценки Qanta">
        <div className="shell pulse-inner">
          <span className="pulse-title"><Flame size={17} /> Сейчас в Qanta</span>
          <div className="pulse-items">
            {data.pulse.map((item) => (
              <Link href={`/markets/id/${item.id}`} key={item.id}>
                <span>{item.label}</span>
                <strong>{item.value}%</strong>
                {item.change === null
                  ? <em>24ч · —</em>
                  : <em className={item.change >= 0 ? "positive" : "negative"}>{item.change > 0 ? "+" : ""}{item.change.toFixed(1)}</em>}
              </Link>
            ))}
          </div>
        </div>
      </section>

      <section className="shell onboarding-strip" aria-labelledby="onboarding-title">
        <div><span className="section-kicker">Как это работает</span><h2 id="onboarding-title">Заявка — ещё не сделка</h2></div>
        <ol>
          <li><span>01</span><div><strong>Выберите исход</strong><p>«Да / UP» выигрывает только при close &gt; open; равенство означает «Нет / NOT_UP».</p></div></li>
          <li><span>02</span><div><strong>Подтвердите цену</strong><p>Покупка идёт от лучшей заявки. Защита цены ограничивает максимальное списание.</p></div></li>
          <li><span>03</span><div><strong>Дождитесь исполнения</strong><p>Заявка может исполниться полностью, частично или не исполниться. Позиция появляется только после сделки.</p></div></li>
        </ol>
        <div className="onboarding-payout"><Clock3 size={18} /><span><strong>1 контракт → 1 VUSD при победе</strong><small>Комиссия пилота: 0 VUSD</small></span></div>
      </section>

      <div className="shell home-layout">
        <HomeDiscovery categories={data.categories} markets={data.markets} />

        <aside className="home-sidebar" aria-label="Сводка сообщества">
          <section className="sidebar-panel stats-panel">
            <span className="section-kicker">Сегодня в Qanta</span>
            <div className="platform-stat"><span>Объём за 24 часа</span><strong>{data.platformStats.volume24h === null ? "Нет данных" : formatCompactPoints(data.platformStats.volume24h)}</strong></div>
            <div className="platform-stat"><span>Открытых рынков</span><strong>{data.platformStats.openMarkets}</strong></div>
            <div className="platform-stat"><span>Сейчас онлайн</span><strong className={data.platformStats.tradersOnline === null ? undefined : "online-stat"}>{data.platformStats.tradersOnline === null ? "Нет данных" : <><i />{data.platformStats.tradersOnline.toLocaleString("ru-RU")}</>}</strong></div>
          </section>

          <section className="sidebar-panel compact-leaderboard">
            <div className="sidebar-panel-heading">
              <div><span className="section-kicker">Демо-сезон</span><h2>{data.leaderboard.length ? "Лидеры недели" : "Рейтинг формируется"}</h2></div>
              <Link href="/leaderboard">Все</Link>
            </div>
            <ol>
              {data.leaderboard.map((entry) => (
                <li key={entry.handle}>
                  <span className="rank-number">{entry.rank}</span>
                  <UserAvatar initials={entry.initials} imageUrl={entry.avatarUrl} size="sm" accent={entry.rank === 2 ? "blue" : entry.rank === 3 ? "orange" : "lime"} />
                  <Link href={`/u/${entry.handle}`}><strong>{entry.displayName}</strong><span>@{entry.handle}</span></Link>
                  <em>{formatSignedPoints(entry.score)}</em>
                </li>
              ))}
            </ol>
            {!data.leaderboard.length && <p className="compact-empty-copy">Первые участники появятся после расчёта рынков.</p>}
          </section>

          <section className="sidebar-panel principle-panel">
            <span className="principle-number">01</span>
            <h2>Цена — это мнение, которое можно проверить.</h2>
            <p>Контракт по 0,64 VUSD означает рыночную оценку около 64%. Это мнение участников, а не гарантия результата.</p>
            <Link href="/register">Как начать <ArrowRight size={16} /></Link>
          </section>
        </aside>
      </div>
    </>
  );
}
