import { SiteLink as Link } from "@/components/site-link";
import { pick } from "@/lib/locale";
import { getServerLocale } from "@/lib/server-locale";
import { currentSiteName, sitePageMetadata as pageMetadata } from "@/lib/server-page-metadata";

export async function generateMetadata() {
  const locale = await getServerLocale();
  return pageMetadata("/about", pick(locale, "О Premarex — рынки прогнозов", "About Premarex — prediction markets"),
    pick(locale, "Что такое Premarex: прогнозы на криптовалюты, Forex, экономические и природные события. Виртуальный VUSD и проверяемые результаты.",
      "What is Premarex? Cryptocurrency, Forex, economic and natural-event prediction markets with virtual VUSD and verifiable results."), locale);
}

export default async function AboutPage() {
  const locale = await getServerLocale();
  const site = await currentSiteName();
  const t = (ru: string, en: string) => pick(locale, ru, en).replaceAll("Premarex", () => site);
  return <article className="shell knowledge-page">
    <header>
      <span className="section-kicker">{t("О проекте", "About the project")}</span>
      <h1>{t("Premarex: проверяйте свои прогнозы", "Premarex: put your predictions to the test")}</h1>
      <p className="knowledge-lead">{t("Premarex — платформа рынков прогнозов. Участники выбирают исходы событий и торгуют контрактами друг с другом на виртуальный баланс VUSD.", "Premarex is a prediction market platform. Participants choose event outcomes and trade contracts with one another using a virtual VUSD balance.")}</p>
    </header>
    <section>
      <h2>{t("Один рынок — конкретный вопрос", "One market, one specific question")}</h2>
      <p>{t("Будет ли цена выше зафиксированного уровня? Вырастет ли экономический показатель? Какой окажется температура в выбранном городе? У каждого рынка есть свой вопрос, сроки, возможные исходы и правила определения результата.", "Will a price finish above a fixed level? Will an economic indicator increase? What temperature will a city record? Each market has its own question, deadlines, outcomes and resolution rules.")}</p>
      <p>{t("На платформе представлены рынки криптовалют, Forex и CFD, экономических релизов, землетрясений и температуры. Доступный набор событий меняется по мере их публикации и завершения.", "The platform covers cryptocurrency, Forex and CFD prices, economic releases, earthquakes and temperature. Available events change as markets are published and completed.")}</p>
    </section>
    <section>
      <h2>{t("VUSD — только виртуальный баланс", "VUSD is a virtual balance")}</h2>
      <p>{t("VUSD не имеет денежной стоимости. Его нельзя купить, вывести, обменять или конвертировать в деньги или криптовалюту. Результаты на Premarex отражают участие в демонстрационной среде, а не доход от инвестиций.", "VUSD has no cash value. It cannot be purchased, withdrawn, exchanged or converted into money or cryptocurrency. Premarex results reflect participation in a demo environment, not investment returns.")}</p>
    </section>
    <section>
      <h2>{t("Результат можно проверить", "Results can be checked")}</h2>
      <p>{t("В карточке рынка указаны правила и источник данных. Момент завершения торговли может отличаться от момента наблюдения результата. После определения исхода расчёт проходит по правилам рынка; отсутствие данных не означает автоматическую победу одной стороны.", "A market page states its rules and data source. Trading can end before the outcome observation. Once the outcome is determined, settlement follows the market rules; missing data does not automatically make either side a winner.")}</p>
      <p>{t("Цена контракта складывается из заявок участников. Она показывает рыночную оценку, которая может меняться, и не гарантирует наступление события.", "Contract prices come from participant orders. They express a market assessment that can change and do not guarantee an outcome.")}</p>
    </section>
    <nav className="knowledge-links" aria-label={t("Далее", "Explore next")}>
      <Link href="/how-it-works">{t("Разобраться в механике →", "Understand the mechanics →")}</Link>
      <Link href="/">{t("Открыть рынки →", "Explore markets →")}</Link>
    </nav>
  </article>;
}
