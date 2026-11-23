"use client";

import { SiteLink as Link } from "@/components/site-link";
import { useRouter } from "next/navigation";
import { ChangeEvent, FormEvent, KeyboardEvent, useCallback, useEffect, useRef, useState } from "react";
import { ArrowUpRight, Check, Clock3, Eye, ImageUp, Layers3, LockKeyhole, MoreHorizontal, Plus, Radio, Save, TrendingUp, UserRound, WalletCards, X } from "lucide-react";
import { sessionChangedEvent } from "@/lib/brand";
import { BrowserApiError, cancelAccountOrder, updateAccountProfile, uploadAccountAvatar } from "@/lib/browser-api";
import { formatAtomAmount, formatContractPrice, formatPoints, formatProbability, formatSignedPoints } from "@/lib/format";
import { usePrivateRealtime, type RealtimeConnectionState } from "@/lib/realtime";
import type { AccountOrder, AccountOrderStatus, PortfolioSnapshot } from "@/lib/types";
import { LocalDateTime } from "./local-date-time";
import { useI18n } from "./i18n-provider";
import { MiniLine } from "./mini-line";
import { PasswordChange } from "./password-change";
import { UserAvatar } from "./user-avatar";

const allowedAvatarTypes = new Set(["image/jpeg", "image/png", "image/webp", "image/gif"]);
const maxAvatarBytes = 5 * 1024 * 1024;
type PortfolioTab = "positions" | "orders" | "trades" | "balance";
const portfolioTabOrder: PortfolioTab[] = ["positions", "orders", "trades", "balance"];

function mapOrderStatus(status: string): AccountOrderStatus {
  switch (status.toLocaleLowerCase("en").replaceAll("_", "")) {
    case "open": return "open";
    case "partiallyfilled": return "partially_filled";
    case "filled": return "filled";
    case "cancelled": return "cancelled";
    case "rejected": return "rejected";
    case "expired": return "expired";
    default: return "cancelled";
  }
}

export function PortfolioView({ portfolio, liveMode = false }: { portfolio: PortfolioSnapshot; liveMode?: boolean }) {
  const { locale, localeTag, t } = useI18n();
  const privateRealtimeLabels: Record<RealtimeConnectionState, string> = {
    disabled: t("Демо-данные", "Demo data"),
    connecting: t("Подключаем обновления", "Connecting updates"),
    connected: t("Данные обновляются live", "Data updates live"),
    reconnecting: t("Восстанавливаем обновления", "Restoring updates"),
    disconnected: t("Realtime временно недоступен", "Realtime temporarily unavailable"),
  };
  const orderStatusLabels: Record<AccountOrderStatus, string> = {
    open: t("Открыта · сделок пока нет", "Open · no trades yet"),
    partially_filled: t("Частично исполнена", "Partially filled"),
    filled: t("Исполнена", "Filled"),
    cancelled: t("Отменена", "Cancelled"),
    rejected: t("Отклонена", "Rejected"),
    expired: t("Истекла", "Expired"),
  };
  const ledgerTypeLabels: Record<string, string> = {
    Genesis: t("Создание баланса", "Balance creation"),
    Grant: t("Стартовый грант", "Starting grant"),
    OrderReserve: t("Резерв под заявку", "Order reserve"),
    OrderRelease: t("Освобождение резерва", "Reserve release"),
    Fill: t("Исполненная сделка", "Executed trade"),
    TradingFee: t("Торговая комиссия", "Trading fee"),
    Split: t("Создание полного набора", "Complete set creation"),
    Merge: t("Объединение полного набора", "Complete set merge"),
    Settlement: t("Выплата по результату", "Outcome payout"),
    DisputeBondReserve: t("Залог по спору", "Dispute bond reserve"),
    DisputeBondRelease: t("Возврат залога по спору", "Dispute bond release"),
    DisputeBondForfeit: t("Удержание залога по спору", "Dispute bond forfeiture"),
    ResolutionCompensation: t("Доплата после пересмотра", "Resolution compensation"),
    Adjustment: t("Корректирующая операция", "Adjustment"),
  };
  const router = useRouter();
  const refreshPortfolio = useCallback(() => {
    router.refresh();
  }, [router]);
  const realtimeState = usePrivateRealtime(liveMode, refreshPortfolio);
  const [cancelResults, setCancelResults] = useState<Record<string, AccountOrder>>({});
  const orders = portfolio.orderHistory.map((order) =>
    (order.status === "open" || order.status === "partially_filled") && cancelResults[order.id]
      ? cancelResults[order.id] : order);
  const [tab, setTab] = useState<PortfolioTab>("positions");
  const [notice, setNotice] = useState("");
  const [pendingOrderId, setPendingOrderId] = useState<string | null>(null);
  const [displayName, setDisplayName] = useState(portfolio.displayName);
  const [bio, setBio] = useState(portfolio.bio);
  const [isPublic, setIsPublic] = useState(portfolio.isPublic);
  const [profilePending, setProfilePending] = useState(false);
  const [profileFeedback, setProfileFeedback] = useState("");
  const [avatarPreview, setAvatarPreview] = useState(portfolio.avatarUrl ?? null);
  const [avatarPending, setAvatarPending] = useState(false);
  const [avatarFeedback, setAvatarFeedback] = useState("");
  const [avatarFeedbackTone, setAvatarFeedbackTone] = useState<"success" | "error" | "muted">("muted");
  const avatarObjectUrlRef = useRef<string | null>(null);

  useEffect(() => () => {
    if (avatarObjectUrlRef.current) URL.revokeObjectURL(avatarObjectUrlRef.current);
  }, []);

  function replaceAvatarPreview(nextUrl: string, isObjectUrl = false) {
    if (avatarObjectUrlRef.current) URL.revokeObjectURL(avatarObjectUrlRef.current);
    avatarObjectUrlRef.current = isObjectUrl ? nextUrl : null;
    setAvatarPreview(nextUrl);
  }

  async function selectAvatar(event: ChangeEvent<HTMLInputElement>) {
    const file = event.target.files?.[0];
    event.target.value = "";
    if (!file) return;

    if (!allowedAvatarTypes.has(file.type)) {
      setAvatarFeedbackTone("error");
      setAvatarFeedback(t("Выберите изображение JPEG, PNG, WebP или GIF.", "Choose a JPEG, PNG, WebP, or GIF image."));
      return;
    }
    if (file.size > maxAvatarBytes) {
      setAvatarFeedbackTone("error");
      setAvatarFeedback(t("Файл больше 5 МБ. Выберите изображение меньшего размера.", "The file is larger than 5 MB. Choose a smaller image."));
      return;
    }
    if (file.size === 0) {
      setAvatarFeedbackTone("error");
      setAvatarFeedback(t("Пустой файл нельзя использовать как аватар.", "An empty file cannot be used as an avatar."));
      return;
    }

    replaceAvatarPreview(URL.createObjectURL(file), true);
    if (!liveMode) {
      setAvatarFeedbackTone("muted");
      setAvatarFeedback(t("Предпросмотр готов. В mock-режиме фото не отправляется и сохранится только до обновления страницы.", "Preview ready. In mock mode, the photo is not uploaded and lasts only until refresh."));
      return;
    }

    setAvatarPending(true);
    setAvatarFeedbackTone("muted");
    setAvatarFeedback(t("Загружаем фото…", "Uploading photo…"));
    try {
      const result = await uploadAccountAvatar(file);
      replaceAvatarPreview(result.avatarUrl);
      setAvatarFeedbackTone("success");
      setAvatarFeedback(t("Фото профиля обновлено.", "Profile photo updated."));
      window.dispatchEvent(new Event(sessionChangedEvent));
      router.refresh();
    } catch (error) {
      setAvatarFeedbackTone("error");
      setAvatarFeedback(error instanceof BrowserApiError ? error.message : t("Не удалось загрузить фото. Попробуйте ещё раз.", "Could not upload the photo. Try again."));
    } finally {
      setAvatarPending(false);
    }
  }

  async function cancelOrder(order: AccountOrder) {
    setPendingOrderId(order.id);
    try {
      const resultStatus = liveMode ? mapOrderStatus((await cancelAccountOrder(order.id)).status) : "cancelled";
      setCancelResults((current) => ({ ...current, [order.id]: {
        ...order,
        status: resultStatus,
        remaining: resultStatus === "open" || resultStatus === "partially_filled" ? order.remaining : 0,
        filled: resultStatus === "filled" ? order.quantity : order.filled,
        closedAt: resultStatus === "open" || resultStatus === "partially_filled" ? order.closedAt : new Date().toISOString(),
      } }));
      if (resultStatus === "filled") {
        setNotice(t(`Отменить остаток не удалось: заявка «${order.marketTitle}» уже полностью исполнилась. Обновляем сделки и баланс.`, `The remainder could not be cancelled: the order for “${order.marketTitle}” has already filled. Refreshing trades and balance.`));
      } else if (resultStatus === "cancelled") {
        setNotice(t(`Неисполненный остаток заявки «${order.marketTitle}» отменён${liveMode ? "" : " только в локальном предпросмотре"}. Уже совершённые сделки сохранены.`, `The unfilled remainder of the “${order.marketTitle}” order was cancelled${liveMode ? "" : " in local preview only"}. Completed trades are preserved.`));
      } else {
        setNotice(t(`Сервер вернул статус «${orderStatusLabels[resultStatus]}». Обновляем актуальное состояние заявки.`, `The server returned “${orderStatusLabels[resultStatus]}”. Refreshing the order state.`));
      }
      if (liveMode) {
        window.dispatchEvent(new Event(sessionChangedEvent));
        router.refresh();
      }
    } catch (error) {
      setNotice(error instanceof BrowserApiError ? error.message : t("Не удалось отменить заявку. Попробуйте ещё раз.", "Could not cancel the order. Try again."));
    } finally {
      setPendingOrderId(null);
    }
  }

  async function saveProfile(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const normalizedName = displayName.trim();
    if (normalizedName.length < 2 || normalizedName.length > 40) {
      setProfileFeedback(t("Публичное имя должно содержать от 2 до 40 символов.", "Public name must contain 2 to 40 characters."));
      return;
    }
    setProfilePending(true);
    setProfileFeedback("");
    try {
      if (liveMode) await updateAccountProfile({ displayName: normalizedName, bio: bio.trim(), isPublic });
      setDisplayName(normalizedName);
      setBio((value) => value.trim());
      setProfileFeedback(liveMode ? t("Профиль сохранён.", "Profile saved.") : t("Изменения сохранены локально в mock-режиме.", "Changes saved locally in mock mode."));
      if (liveMode) window.dispatchEvent(new Event(sessionChangedEvent));
    } catch (error) {
      setProfileFeedback(error instanceof BrowserApiError ? error.message : t("Не удалось сохранить профиль. Попробуйте ещё раз.", "Could not save the profile. Try again."));
    } finally {
      setProfilePending(false);
    }
  }

  function movePortfolioTab(event: KeyboardEvent<HTMLButtonElement>, current: PortfolioTab) {
    if (event.key !== "ArrowLeft" && event.key !== "ArrowRight" && event.key !== "Home" && event.key !== "End") return;
    event.preventDefault();
    const currentIndex = portfolioTabOrder.indexOf(current);
    const nextIndex = event.key === "Home"
      ? 0
      : event.key === "End"
        ? portfolioTabOrder.length - 1
        : (currentIndex + (event.key === "ArrowRight" ? 1 : -1) + portfolioTabOrder.length) % portfolioTabOrder.length;
    const nextTab = portfolioTabOrder[nextIndex];
    setTab(nextTab);
    document.getElementById(`portfolio-tab-${nextTab}`)?.focus();
  }

  return (
    <>
      <section className="portfolio-hero">
        <div>
          <span className="section-kicker">{t("Личный кабинет", "Account")}</span>
          <h1>{t("Портфель", "Portfolio")}</h1>
          <p>{t("Позиции, заявки, совершённые сделки и все движения виртуального баланса.", "Positions, orders, completed trades, and every virtual balance movement.")}</p>
          {liveMode && (
            <span className={`account-realtime-state ${realtimeState}`} role="status" aria-live="polite">
              <Radio size={13} /> {privateRealtimeLabels[realtimeState]}
            </span>
          )}
        </div>
        <Link href="/" className="button button-primary"><Plus size={18} /> {t("Найти рынок", "Find a market")}</Link>
      </section>

      <section className="portfolio-summary" aria-label={t("Сводка портфеля", "Portfolio summary")}>
        <article className="summary-card summary-primary">
          <div className="summary-icon"><WalletCards size={20} /></div>
          <span>{t("Стоимость портфеля", "Portfolio value")}</span>
          <strong>{formatPoints(portfolio.portfolioValue, locale)}</strong>
          {portfolio.pnlChange30d === null
            ? <em>{t("История за 30 дней пока недоступна", "30-day history is not available yet")}</em>
            : <em className={portfolio.pnlChange30d >= 0 ? "positive" : "negative"}>{portfolio.pnlChange30d > 0 ? "+" : ""}{new Intl.NumberFormat(localeTag, { minimumFractionDigits: 1, maximumFractionDigits: 1 }).format(portfolio.pnlChange30d)}% {t("за 30 дней", "over 30 days")}</em>}
          {portfolio.equityCurve.length > 1 ? <MiniLine points={portfolio.equityCurve.map((point) => point.value)} label={t("Динамика портфеля за 30 дней", "30-day portfolio history")} /> : null}
        </article>
        <article className="summary-card">
          <div className="summary-icon"><TrendingUp size={20} /></div>
          <span>{t("Текущий результат позиций", "Current position result")}</span>
          <strong className={portfolio.positionsPnl >= 0 ? "positive" : "negative"}>{formatSignedPoints(portfolio.positionsPnl, locale)}</strong>
          <em>{t("Открытые позиции по текущей оценке", "Open positions at current estimates")}</em>
        </article>
        <article className="summary-card">
          <div className="summary-icon"><Layers3 size={20} /></div>
          <span>{t("Открытых позиций", "Open positions")}</span>
          <strong>{portfolio.positions.length.toLocaleString(localeTag)}</strong>
          <em>{portfolio.positions.reduce((sum, position) => sum + position.quantity, 0).toLocaleString(localeTag)} {t("контрактов", "contracts")}</em>
        </article>
        <article className="summary-card balance-card">
          <div className="balance-line"><span>{t("Доступно", "Available")}</span><strong>{formatPoints(portfolio.availableBalance, locale)}</strong></div>
          <div className="balance-line"><span><LockKeyhole size={14} /> {t("В заявках", "In orders")}</span><strong>{formatPoints(portfolio.reservedBalance, locale)}</strong></div>
          <div className="balance-meter"><span style={{ width: `${portfolio.availableBalance + portfolio.reservedBalance > 0 ? (portfolio.reservedBalance / (portfolio.availableBalance + portfolio.reservedBalance)) * 100 : 0}%` }} /></div>
          <em>{t("VUSD · виртуальный баланс · без денежной стоимости", "VUSD · Virtual balance · No cash value")}</em>
        </article>
      </section>

      <section className="portfolio-content">
        <div className="portfolio-tabs" role="tablist" aria-label={t("Раздел портфеля", "Portfolio section")}>
          <button id="portfolio-tab-positions" type="button" role="tab" aria-controls="portfolio-tabpanel" aria-selected={tab === "positions"} tabIndex={tab === "positions" ? 0 : -1} className={tab === "positions" ? "active" : undefined} onKeyDown={(event) => movePortfolioTab(event, "positions")} onClick={() => setTab("positions")}>{t("Позиции", "Positions")} <span>{portfolio.positions.length}</span></button>
          <button id="portfolio-tab-orders" type="button" role="tab" aria-controls="portfolio-tabpanel" aria-selected={tab === "orders"} tabIndex={tab === "orders" ? 0 : -1} className={tab === "orders" ? "active" : undefined} onKeyDown={(event) => movePortfolioTab(event, "orders")} onClick={() => setTab("orders")}>{t("Заявки", "Orders")} <span>{orders.length}</span></button>
          <button id="portfolio-tab-trades" type="button" role="tab" aria-controls="portfolio-tabpanel" aria-selected={tab === "trades"} tabIndex={tab === "trades" ? 0 : -1} className={tab === "trades" ? "active" : undefined} onKeyDown={(event) => movePortfolioTab(event, "trades")} onClick={() => setTab("trades")}>{t("Сделки", "Trades")} <span>{portfolio.trades.length}</span></button>
          <button id="portfolio-tab-balance" type="button" role="tab" aria-controls="portfolio-tabpanel" aria-selected={tab === "balance"} tabIndex={tab === "balance" ? 0 : -1} className={tab === "balance" ? "active" : undefined} onKeyDown={(event) => movePortfolioTab(event, "balance")} onClick={() => setTab("balance")}>{t("Баланс", "Balance")} <span>{portfolio.balanceHistory.length}</span></button>
        </div>

        <div id="portfolio-tabpanel" role="tabpanel" aria-labelledby={`portfolio-tab-${tab}`} tabIndex={0}>
        {tab === "positions" ? (
          portfolio.positions.length ? <div className="data-table-wrap">
            <table className="data-table positions-table">
              <thead><tr><th>{t("Рынок / позиция", "Market / position")}</th><th>{t("Контрактов", "Contracts")}</th><th>{t("Средняя цена", "Average price")}</th><th>{t("Сейчас", "Now")}</th><th>{t("Стоимость", "Value")}</th><th>{t("Результат", "Result")}</th><th><span className="sr-only">{t("Действия", "Actions")}</span></th></tr></thead>
              <tbody>
                {portfolio.positions.map((position) => (
                  <tr key={position.id}>
                    <td>
                      <Link href={`/markets/id/${position.marketId}`} className="table-market-name">{position.marketTitle}</Link>
                      <span className="table-outcome"><i style={{ background: position.color }} />{position.outcome}<em><Clock3 size={12} /><LocalDateTime value={position.closesAt} /></em></span>
                    </td>
                    <td data-label={t("Контрактов", "Contracts")}><strong>{position.quantity.toLocaleString(localeTag)}</strong></td>
                    <td data-label={t("Средняя цена", "Average price")}>{formatContractPrice(position.averagePrice, locale)}</td>
                    <td data-label={t("Сейчас", "Now")}><strong>{formatProbability(position.probability)}</strong></td>
                    <td data-label={t("Стоимость", "Value")}>{formatPoints(position.currentValue, locale)}</td>
                    <td data-label={t("Результат", "Result")}><strong className={position.pnl >= 0 ? "positive" : "negative"}>{formatSignedPoints(position.pnl, locale)}</strong></td>
                    <td><Link className="row-action" href={`/markets/id/${position.marketId}`} aria-label={t(`Открыть ${position.marketTitle}`, `Open ${position.marketTitle}`)}><ArrowUpRight size={17} /></Link></td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div> : <div className="empty-state"><strong>{t("Исполненных позиций пока нет", "No filled positions yet")}</strong><p>{t("Принятая заявка появится здесь только после фактической сделки.", "An accepted order appears here only after an actual trade.")}</p><Link href="/">{t("Перейти к рынкам", "Browse markets")}</Link></div>
        ) : tab === "orders" ? (
          orders.length ? <div className="data-table-wrap">
            <table className="data-table orders-table">
              <thead><tr><th>{t("Рынок / исход", "Market / outcome")}</th><th>{t("Статус", "Status")}</th><th>{t("Сторона", "Side")}</th><th>{t("Лимит", "Limit")}</th><th>{t("Исполнено", "Filled")}</th><th>{t("Комиссия исполнений", "Fill fees")}</th><th>{t("Создана", "Created")}</th><th><span className="sr-only">{t("Действия", "Actions")}</span></th></tr></thead>
              <tbody>
                {orders.map((order) => (
                  <tr key={order.id}>
                    <td><Link href={`/markets/id/${order.marketId}`} className="table-market-name">{order.marketTitle}</Link><span className="table-outcome">{order.outcome}</span></td>
                    <td data-label={t("Статус", "Status")}><span className={`order-status-badge ${order.status}`}>{orderStatusLabels[order.status]}</span></td>
                    <td data-label={t("Сторона", "Side")}><span className={`side-badge ${order.side}`}>{order.side === "buy" ? t("Покупка", "Buy") : t("Продажа", "Sell")}</span></td>
                    <td data-label={t("Лимит", "Limit")}><strong>{formatContractPrice(order.price, locale)}</strong><small className="table-secondary">{order.timeInForce === "IOC" ? t("сразу или отменить", "immediate or cancel") : order.timeInForce === "FOK" ? t("полностью или отменить", "fill or kill") : t("до отмены", "good till cancelled")}</small></td>
                    <td data-label={t("Исполнено", "Filled")}>{order.filled.toLocaleString(localeTag)} / {order.quantity.toLocaleString(localeTag)}</td>
                    <td data-label={t("Комиссия исполнений", "Fill fees")}>
                      <strong>{order.totalFeeAtoms === null ? t("Недоступно", "Unavailable") : formatAtomAmount(order.totalFeeAtoms, locale)}</strong>
                      {order.fillCount > order.fills.length && <small className="table-secondary">{t(`Показаны последние ${order.fills.length} из ${order.fillCount}; итоговая комиссия учитывает все исполнения.`, `Showing the latest ${order.fills.length} of ${order.fillCount}; the total fee includes every fill.`)}</small>}
                      {order.fills.length > 0 && <details className="order-fee-details"><summary>{t("Детали исполнений", "Fill details")}</summary>{order.fills.map((fill) => <div key={fill.id}>
                        <strong>{fill.quantity.toLocaleString(localeTag)} × {formatAtomAmount(fill.priceAtoms, locale)}</strong>
                        <small className="table-secondary">{fill.isMaker ? "Maker" : "Taker"} · {t("ставка", "rate")} {fill.appliedFeeRate} · {formatAtomAmount(fill.feeAtoms, locale)}</small>
                        <small className="table-secondary">{t("Профиль комиссии", "Fee profile")} {fill.feeProfileId ?? t("исторический", "historical")} · {t("версия", "revision")} {fill.feeProfileRevision}</small>
                        <LocalDateTime value={fill.createdAt} />
                      </div>)}</details>}
                    </td>
                    <td data-label={t("Создана", "Created")}><LocalDateTime value={order.createdAt} /></td>
                    <td>{(order.status === "open" || order.status === "partially_filled") && <button className="cancel-order" type="button" disabled={pendingOrderId === order.id} onClick={() => void cancelOrder(order)}><X size={15} /> {pendingOrderId === order.id ? t("Отменяем…", "Cancelling…") : t("Отменить остаток", "Cancel remainder")}</button>}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div> : <div className="empty-state"><strong>{t("Заявок пока нет", "No orders yet")}</strong><p>{t("Здесь отдельно отображаются заявка, её исполненная часть и окончательный статус.", "Orders, their filled portions, and final status appear here separately.")}</p><Link href="/">{t("Перейти к рынкам", "Browse markets")}</Link></div>
        ) : tab === "trades" ? (
          portfolio.trades.length ? <div className="data-table-wrap">
            <table className="data-table trades-history-table">
              <thead><tr><th>{t("Рынок / исход", "Market / outcome")}</th><th>{t("Действие", "Action")}</th><th>{t("Цена", "Price")}</th><th>{t("Контрактов", "Contracts")}</th><th>{t("Стоимость без комиссии", "Order Value")}</th><th>{t("Комиссия / ставка", "Fee / rate")}</th><th>{t("С учётом комиссии", "Including fee")}</th><th>{t("Время", "Time")}</th></tr></thead>
              <tbody>{portfolio.trades.map((trade) => <tr key={trade.id}>
                <td><Link href={`/markets/id/${trade.marketId}`} className="table-market-name">{trade.marketTitle}</Link><span className="table-outcome">{trade.outcome}</span></td>
                <td data-label={t("Действие", "Action")}><span className={`side-badge ${trade.side}`}>{trade.side === "buy" ? t("Куплено", "Bought") : t("Продано", "Sold")}</span><small className="table-secondary">{trade.isMaker ? t("заявка ждала в книге", "order rested in the book") : t("исполнено сразу", "filled immediately")}</small></td>
                <td data-label={t("Цена", "Price")}><strong>{formatContractPrice(trade.price, locale)}</strong></td>
                <td data-label={t("Контрактов", "Contracts")}>{trade.quantity.toLocaleString(localeTag)}</td>
                <td data-label={t("Стоимость без комиссии", "Order Value")}>{formatAtomAmount(Math.round(trade.total * 10_000), locale)}</td>
                <td data-label={t("Комиссия / ставка", "Fee / rate")}><strong>{trade.feeAtoms === null ? t("Недоступно", "Unavailable") : formatAtomAmount(trade.feeAtoms, locale)}</strong><small className="table-secondary">{trade.appliedFeeRate ?? "—"} · {t("версия", "revision")} {trade.feeProfileRevision ?? "—"}</small></td>
                <td data-label={t("С учётом комиссии", "Including fee")}>{trade.feeAtoms === null ? "—" : formatAtomAmount(Math.round(trade.total * 10_000) + (trade.side === "buy" ? trade.feeAtoms : -trade.feeAtoms), locale)}</td>
                <td data-label={t("Время", "Time")}><LocalDateTime value={trade.createdAt} /></td>
              </tr>)}</tbody>
            </table>
          </div> : <div className="empty-state"><strong>{t("Сделок пока нет", "No trades yet")}</strong><p>{t("Открытая заявка с нулевым исполнением не считается сделкой.", "An open order with zero fills is not a trade.")}</p></div>
        ) : (
          portfolio.balanceHistory.length ? <div className="data-table-wrap">
            <table className="data-table balance-history-table">
              <thead><tr><th>{t("Операция", "Operation")}</th><th>{t("Часть баланса", "Balance bucket")}</th><th>{t("Изменение", "Change")}</th><th>{t("Время", "Time")}</th><th>{t("Ссылка", "Reference")}</th></tr></thead>
              <tbody>{portfolio.balanceHistory.map((movement) => <tr key={movement.id}>
                <td><strong>{ledgerTypeLabels[movement.type] ?? movement.type}</strong></td>
                <td data-label={t("Часть баланса", "Balance bucket")}>{movement.bucket === "available" ? t("Доступно", "Available") : movement.bucket === "reserved" ? t("Зарезервировано", "Reserved") : t("Обеспечение", "Collateral")}</td>
                <td data-label={t("Изменение", "Change")}><strong className={movement.amount >= 0 ? "positive" : "negative"}>{movement.amount > 0 ? "+" : ""}{formatAtomAmount(Math.round(movement.amount * 10_000), locale)}</strong></td>
                <td data-label={t("Время", "Time")}><LocalDateTime value={movement.createdAt} /></td>
                <td data-label={t("Ссылка", "Reference")}><code>{movement.reference}</code></td>
              </tr>)}</tbody>
            </table>
          </div> : <div className="empty-state"><strong>{t("История баланса пока пуста", "Balance history is empty")}</strong><p>{t("Гранты, резервы, сделки, освобождения и выплаты появятся здесь отдельными неизменяемыми записями.", "Grants, reserves, trades, releases, and payouts appear here as separate immutable entries.")}</p></div>
        )}
        </div>
      </section>

      <section className="account-profile-panel" aria-labelledby="account-profile-title">
        <div className="account-profile-intro">
          <div className="account-avatar-editor">
            <UserAvatar
              initials={displayName.split(/\s+/).slice(0, 2).map((part) => part[0] ?? "").join("").toLocaleUpperCase(localeTag)}
              imageUrl={avatarPreview}
              size="lg"
            />
            <label className={`account-avatar-upload ${avatarPending ? "disabled" : ""}`} aria-disabled={avatarPending}>
              <ImageUp size={14} />
              <span>{avatarPending ? t("Загрузка…", "Uploading…") : t("Загрузить фото", "Upload photo")}</span>
              <input
                className="sr-only"
                type="file"
                accept="image/jpeg,image/png,image/webp,image/gif"
                disabled={avatarPending}
                onChange={(event) => void selectAvatar(event)}
              />
            </label>
            <small>{t("JPEG, PNG, WebP или GIF · до 5 МБ", "JPEG, PNG, WebP, or GIF · up to 5 MB")}</small>
            <span className={`account-avatar-feedback ${avatarFeedbackTone}`} role="status" aria-live="polite">{avatarFeedback}</span>
          </div>
          <div><span className="section-kicker">{t("Публичный профиль", "Public profile")}</span><h2 id="account-profile-title">{t("Настройте, как вас видит рынок", "Choose how the market sees you")}</h2><p>{t("Никнейм", "Handle")} <strong>@{portfolio.handle}</strong> {t("закреплён за аккаунтом. Фото будет видно в профиле и рейтинге.", "is tied to your account. Your photo is visible in your profile and the leaderboard.")}</p></div>
        </div>
        <form className="account-profile-form" onSubmit={saveProfile}>
          <label><span><UserRound size={15} /> {t("Публичное имя", "Public name")}</span><input value={displayName} minLength={2} maxLength={40} onChange={(event) => setDisplayName(event.target.value)} required /></label>
          <label><span>{t("О себе", "About")} <em>{bio.length.toLocaleString(localeTag)}/{(280).toLocaleString(localeTag)}</em></span><textarea value={bio} maxLength={280} rows={4} placeholder={t("Какие темы вы знаете лучше всего?", "Which topics do you know best?")} onChange={(event) => setBio(event.target.value)} /></label>
          <label className="profile-visibility-toggle">
            <input type="checkbox" checked={isPublic} onChange={(event) => setIsPublic(event.target.checked)} />
            <span><i><Check size={12} /></i><span><strong><Eye size={14} /> {t("Публичный профиль", "Public profile")}</strong><em>{t("Другие участники увидят bio и статистику рассчитанных рынков.", "Other participants will see your bio and resolved-market statistics.")}</em></span></span>
          </label>
          <div className="profile-form-footer">
            <span role="status" aria-live="polite">{profileFeedback}</span>
            <button className="button button-primary" type="submit" disabled={profilePending}><Save size={16} />{profilePending ? t("Сохраняем…", "Saving…") : t("Сохранить профиль", "Save profile")}</button>
          </div>
        </form>
        <PasswordChange liveMode={liveMode} />
      </section>

      <p className="sr-only" role="status" aria-live="polite">{notice}</p>
      {notice && <button type="button" className="portfolio-toast" onClick={() => setNotice("")}><span>{notice}</span><MoreHorizontal size={16} /></button>}
    </>
  );
}
