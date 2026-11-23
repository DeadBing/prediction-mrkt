import { SiteLink as Link } from "@/components/site-link";
import { pick } from "@/lib/locale";
import { getServerLocale } from "@/lib/server-locale";
import { currentSiteName, sitePageMetadata as pageMetadata } from "@/lib/server-page-metadata";

export async function generateMetadata() {
  const locale = await getServerLocale();
  return pageMetadata("/how-it-works", pick(locale, "Как работают рынки прогнозов Premarex", "How Premarex prediction markets work"),
    pick(locale, "Как выбрать исход, купить контракт, отменить заявку и проверить результат на Premarex. Ответы на вопросы о виртуальном VUSD.",
      "Learn how to choose an outcome, buy a contract, cancel an order and check a result on Premarex. Virtual VUSD explained."), locale);
}

export default async function HowItWorksPage() {
  const locale = await getServerLocale();
  const site = await currentSiteName();
  const t = (ru: string, en: string) => pick(locale, ru, en).replaceAll("Premarex", () => site);
  return <article className="shell knowledge-page">
    <header>
      <span className="section-kicker">{t("Руководство", "A practical guide")}</span>
      <h1>{t("От вопроса до результата", "From question to result")}</h1>
      <p className="knowledge-lead">{t("На рынке прогнозов вы выбираете исход конкретного события. На Premarex участие проходит на виртуальный VUSD без денежной стоимости.", "A prediction market lets you choose the outcome of a specific event. On Premarex, participation uses virtual VUSD with no cash value.")}</p>
    </header>
    <section>
      <h2>{t("01. Прочитайте вопрос и правила", "01. Read the question and rules")}</h2>
      <p>{t("Откройте рынок и проверьте исходы, источник данных, время окончания торговли и момент определения результата. Например, в часовом рынке роста цены ответ «Да» выигрывает, только если финальная цена строго выше зафиксированной цены открытия; равенство означает «Нет». Для других рынков действуют их собственные условия.", "Open a market and check its outcomes, data source, trading deadline and observation time. In an hourly price-up market, for example, Yes wins only if the final price is strictly above the frozen opening price; a tie means No. Other markets have their own conditions.")}</p>
    </section>
    <section>
      <h2>{t("02. Выберите исход и разместите заявку", "02. Choose an outcome and place an order")}</h2>
      <p>{t("Заявки сопоставляются с заявками других участников. Покупка может исполниться полностью, частично или остаться без исполнения. Размещение заявки само по себе не означает, что контракт уже куплен. Цена и доступное количество зависят от книги заявок.", "Orders are matched with other participants' orders. A purchase can fill fully, partially or remain unfilled. Placing an order does not itself mean a contract has been bought. Price and available quantity depend on the order book.")}</p>
    </section>
    <section>
      <h2>{t("03. Следите за позицией", "03. Follow your position")}</h2>
      <p>{t("В портфеле видны позиции и заявки. Неисполненный остаток заявки можно отменить. Продать можно только принадлежащие вам контракты, а исполнение продажи зависит от встречных заявок. Закрытие торговли не означает немедленное определение победителя.", "Your portfolio shows positions and orders. You can cancel an unfilled order remainder. Only contracts you own can be sold, and a sale depends on matching orders. The end of trading does not mean a winner is determined immediately.")}</p>
    </section>
    <section>
      <h2>{t("04. Проверьте итог", "04. Check the result")}</h2>
      <p>{t("Итог определяется по опубликованным правилам и данным указанного источника. При обычном бинарном расчёте выигравший контракт даёт 1 VUSD, проигравший — 0 VUSD. Для отмены рынка или особого расчёта смотрите опубликованный результат и распределение выплат. Ошибка источника может задержать расчёт.", "The outcome follows the published rules and the stated data source. In a standard binary settlement, a winning contract pays 1 VUSD and a losing contract pays 0 VUSD. For a void or special settlement, check the published result and payout allocation. A data-source error can delay settlement.")}</p>
    </section>
    <section>
      <h2>{t("Частые вопросы", "Common questions")}</h2>
      <h3>{t("Можно ли вывести VUSD?", "Can I withdraw VUSD?")}</h3>
      <p>{t("Нет. VUSD нельзя купить, вывести или обменять на реальные деньги или криптовалюту.", "No. VUSD cannot be purchased, withdrawn or exchanged for real money or cryptocurrency.")}</p>
      <h3>{t("Цена 70% означает гарантированную вероятность?", "Does a 70% price guarantee a probability?")}</h3>
      <p>{t("Нет. Это оценка, выраженная ценами контрактов участников. Она зависит от торговой активности и доступных заявок и может оказаться ошибочной.", "No. It is an assessment expressed through participants' contract prices. It depends on trading activity and available orders and can be wrong.")}</p>
      <h3>{t("Почему рынок открыт, но заявка не принимается?", "Why might an open market reject an order?")}</h3>
      <p>{t("Приём заявок зависит также от времени начала и окончания торговли и ограничений платформы. Ориентируйтесь на сроки и доступные действия в карточке рынка.", "Order acceptance also depends on the trading window and platform restrictions. Check the deadlines and available actions on the market page.")}</p>
    </section>
    <nav className="knowledge-links" aria-label={t("Далее", "Explore next")}>
      <Link href="/">{t("Выбрать рынок →", "Choose a market →")}</Link>
      <Link href="/about">{t("О Premarex →", "About Premarex →")}</Link>
    </nav>
  </article>;
}
