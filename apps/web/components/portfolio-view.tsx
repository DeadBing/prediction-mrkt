"use client";

import Link from "next/link";
import { useRouter } from "next/navigation";
import { ChangeEvent, FormEvent, useCallback, useEffect, useRef, useState } from "react";
import { ArrowUpRight, Check, Clock3, Eye, ImageUp, Layers3, LockKeyhole, MoreHorizontal, Plus, Radio, Save, TrendingUp, UserRound, WalletCards, X } from "lucide-react";
import { BrowserApiError, cancelAccountOrder, updateAccountProfile, uploadAccountAvatar } from "@/lib/browser-api";
import { formatMarketDate, formatPoints, formatProbability, formatSignedPoints } from "@/lib/format";
import { usePrivateRealtime, type RealtimeConnectionState } from "@/lib/realtime";
import type { OpenOrder, PortfolioSnapshot } from "@/lib/types";
import { MiniLine } from "./mini-line";
import { UserAvatar } from "./user-avatar";

const privateRealtimeLabels: Record<RealtimeConnectionState, string> = {
  disabled: "Демо-данные",
  connecting: "Подключаем обновления",
  connected: "Данные обновляются live",
  reconnecting: "Восстанавливаем обновления",
  disconnected: "Realtime временно недоступен",
};

const allowedAvatarTypes = new Set(["image/jpeg", "image/png", "image/webp"]);
const maxAvatarBytes = 5 * 1024 * 1024;

export function PortfolioView({ portfolio, liveMode = false }: { portfolio: PortfolioSnapshot; liveMode?: boolean }) {
  const router = useRouter();
  const refreshPortfolio = useCallback(() => router.refresh(), [router]);
  const realtimeState = usePrivateRealtime(liveMode, refreshPortfolio);
  const [orders, setOrders] = useState<OpenOrder[]>(portfolio.orders);
  const [tab, setTab] = useState<"positions" | "orders">("positions");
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
      setAvatarFeedback("Выберите изображение JPEG, PNG или WebP.");
      return;
    }
    if (file.size > maxAvatarBytes) {
      setAvatarFeedbackTone("error");
      setAvatarFeedback("Файл больше 5 МБ. Выберите изображение меньшего размера.");
      return;
    }
    if (file.size === 0) {
      setAvatarFeedbackTone("error");
      setAvatarFeedback("Пустой файл нельзя использовать как аватар.");
      return;
    }

    replaceAvatarPreview(URL.createObjectURL(file), true);
    if (!liveMode) {
      setAvatarFeedbackTone("muted");
      setAvatarFeedback("Предпросмотр готов. В mock-режиме фото не отправляется и сохранится только до обновления страницы.");
      return;
    }

    setAvatarPending(true);
    setAvatarFeedbackTone("muted");
    setAvatarFeedback("Загружаем фото…");
    try {
      const result = await uploadAccountAvatar(file);
      replaceAvatarPreview(result.avatarUrl);
      setAvatarFeedbackTone("success");
      setAvatarFeedback("Фото профиля обновлено.");
      window.dispatchEvent(new Event("puls:session-changed"));
      router.refresh();
    } catch (error) {
      setAvatarFeedbackTone("error");
      setAvatarFeedback(error instanceof BrowserApiError ? error.message : "Не удалось загрузить фото. Попробуйте ещё раз.");
    } finally {
      setAvatarPending(false);
    }
  }

  async function cancelOrder(order: OpenOrder) {
    setPendingOrderId(order.id);
    try {
      if (liveMode) await cancelAccountOrder(order.id);
      setOrders((current) => current.filter((item) => item.id !== order.id));
      setNotice(`Заявка «${order.marketTitle}» отменена${liveMode ? "" : " в локальном mock-режиме"}.`);
    } catch (error) {
      setNotice(error instanceof BrowserApiError ? error.message : "Не удалось отменить заявку. Попробуйте ещё раз.");
    } finally {
      setPendingOrderId(null);
    }
  }

  async function saveProfile(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const normalizedName = displayName.trim();
    if (normalizedName.length < 2 || normalizedName.length > 40) {
      setProfileFeedback("Публичное имя должно содержать от 2 до 40 символов.");
      return;
    }
    setProfilePending(true);
    setProfileFeedback("");
    try {
      if (liveMode) await updateAccountProfile({ displayName: normalizedName, bio: bio.trim(), isPublic });
      setDisplayName(normalizedName);
      setBio((value) => value.trim());
      setProfileFeedback(liveMode ? "Профиль сохранён." : "Изменения сохранены локально в mock-режиме.");
      if (liveMode) window.dispatchEvent(new Event("puls:session-changed"));
    } catch (error) {
      setProfileFeedback(error instanceof BrowserApiError ? error.message : "Не удалось сохранить профиль. Попробуйте ещё раз.");
    } finally {
      setProfilePending(false);
    }
  }

  return (
    <>
      <section className="portfolio-hero">
        <div>
          <span className="section-kicker">Личный кабинет</span>
          <h1>Портфель</h1>
          <p>Позиции, заявки и результат ваших прогнозов в одном месте.</p>
          {liveMode && (
            <span className={`account-realtime-state ${realtimeState}`} role="status" aria-live="polite">
              <Radio size={13} /> {privateRealtimeLabels[realtimeState]}
            </span>
          )}
        </div>
        <Link href="/" className="button button-primary"><Plus size={18} /> Найти рынок</Link>
      </section>

      <section className="portfolio-summary" aria-label="Сводка портфеля">
        <article className="summary-card summary-primary">
          <div className="summary-icon"><WalletCards size={20} /></div>
          <span>Стоимость портфеля</span>
          <strong>{formatPoints(portfolio.portfolioValue)}</strong>
          {portfolio.pnlChange30d === null
            ? <em>История за 30 дней пока недоступна</em>
            : <em className={portfolio.pnlChange30d >= 0 ? "positive" : "negative"}>{portfolio.pnlChange30d > 0 ? "+" : ""}{portfolio.pnlChange30d.toFixed(1).replace(".", ",")}% за 30 дней</em>}
          {portfolio.equityCurve.length > 1 ? <MiniLine points={portfolio.equityCurve.map((point) => point.value)} label="Динамика портфеля за 30 дней" /> : null}
        </article>
        <article className="summary-card">
          <div className="summary-icon"><TrendingUp size={20} /></div>
          <span>Текущий результат позиций</span>
          <strong className={portfolio.positionsPnl >= 0 ? "positive" : "negative"}>{formatSignedPoints(portfolio.positionsPnl)}</strong>
          <em>Открытые позиции по текущей оценке</em>
        </article>
        <article className="summary-card">
          <div className="summary-icon"><Layers3 size={20} /></div>
          <span>Открытых позиций</span>
          <strong>{portfolio.positions.length}</strong>
          <em>{portfolio.positions.reduce((sum, position) => sum + position.quantity, 0).toLocaleString("ru-RU")} контрактов</em>
        </article>
        <article className="summary-card balance-card">
          <div className="balance-line"><span>Доступно</span><strong>{formatPoints(portfolio.availableBalance)}</strong></div>
          <div className="balance-line"><span><LockKeyhole size={14} /> В заявках</span><strong>{formatPoints(portfolio.reservedBalance)}</strong></div>
          <div className="balance-meter"><span style={{ width: `${portfolio.availableBalance + portfolio.reservedBalance > 0 ? (portfolio.reservedBalance / (portfolio.availableBalance + portfolio.reservedBalance)) * 100 : 0}%` }} /></div>
        </article>
      </section>

      <section className="portfolio-content">
        <div className="portfolio-tabs" role="tablist" aria-label="Раздел портфеля">
          <button type="button" role="tab" aria-selected={tab === "positions"} className={tab === "positions" ? "active" : undefined} onClick={() => setTab("positions")}>Позиции <span>{portfolio.positions.length}</span></button>
          <button type="button" role="tab" aria-selected={tab === "orders"} className={tab === "orders" ? "active" : undefined} onClick={() => setTab("orders")}>Открытые заявки <span>{orders.length}</span></button>
        </div>

        {tab === "positions" ? (
          <div className="data-table-wrap">
            <table className="data-table positions-table">
              <thead><tr><th>Рынок / позиция</th><th>Контрактов</th><th>Средняя цена</th><th>Сейчас</th><th>Стоимость</th><th>Результат</th><th><span className="sr-only">Действия</span></th></tr></thead>
              <tbody>
                {portfolio.positions.map((position) => (
                  <tr key={position.id}>
                    <td>
                      <Link href={`/markets/id/${position.marketId}`} className="table-market-name">{position.marketTitle}</Link>
                      <span className="table-outcome"><i style={{ background: position.color }} />{position.outcome}<em><Clock3 size={12} />{formatMarketDate(position.closesAt)}</em></span>
                    </td>
                    <td data-label="Контрактов"><strong>{position.quantity}</strong></td>
                    <td data-label="Средняя цена">{position.averagePrice} кр.</td>
                    <td data-label="Сейчас"><strong>{formatProbability(position.probability)}</strong></td>
                    <td data-label="Стоимость">{formatPoints(position.currentValue)}</td>
                    <td data-label="Результат"><strong className={position.pnl >= 0 ? "positive" : "negative"}>{formatSignedPoints(position.pnl)}</strong></td>
                    <td><Link className="row-action" href={`/markets/id/${position.marketId}`} aria-label={`Открыть ${position.marketTitle}`}><ArrowUpRight size={17} /></Link></td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        ) : orders.length ? (
          <div className="data-table-wrap">
            <table className="data-table orders-table">
              <thead><tr><th>Рынок / исход</th><th>Сторона</th><th>Цена</th><th>Исполнено</th><th>Создана</th><th><span className="sr-only">Действия</span></th></tr></thead>
              <tbody>
                {orders.map((order) => (
                  <tr key={order.id}>
                    <td><Link href={`/markets/id/${order.marketId}`} className="table-market-name">{order.marketTitle}</Link><span className="table-outcome">{order.outcome}</span></td>
                    <td data-label="Сторона"><span className={`side-badge ${order.side}`}>{order.side === "buy" ? "Покупка" : "Продажа"}</span></td>
                    <td data-label="Цена"><strong>{order.price} кр.</strong></td>
                    <td data-label="Исполнено">{order.filled} / {order.quantity}</td>
                    <td data-label="Создана">{formatMarketDate(order.createdAt)}</td>
                    <td><button className="cancel-order" type="button" disabled={pendingOrderId === order.id} onClick={() => cancelOrder(order)}><X size={15} /> {pendingOrderId === order.id ? "Отменяем…" : "Отменить"}</button></td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        ) : (
          <div className="empty-state"><strong>Открытых заявок нет</strong><p>Все заявки исполнены или отменены.</p><Link href="/">Перейти к рынкам</Link></div>
        )}
      </section>

      <section className="account-profile-panel" aria-labelledby="account-profile-title">
        <div className="account-profile-intro">
          <div className="account-avatar-editor">
            <UserAvatar
              initials={displayName.split(/\s+/).slice(0, 2).map((part) => part[0] ?? "").join("").toLocaleUpperCase("ru")}
              imageUrl={avatarPreview}
              size="lg"
            />
            <label className={`account-avatar-upload ${avatarPending ? "disabled" : ""}`} aria-disabled={avatarPending}>
              <ImageUp size={14} />
              <span>{avatarPending ? "Загрузка…" : "Загрузить фото"}</span>
              <input
                className="sr-only"
                type="file"
                accept="image/jpeg,image/png,image/webp"
                disabled={avatarPending}
                onChange={(event) => void selectAvatar(event)}
              />
            </label>
            <small>JPEG, PNG или WebP · до 5 МБ</small>
            <span className={`account-avatar-feedback ${avatarFeedbackTone}`} role="status" aria-live="polite">{avatarFeedback}</span>
          </div>
          <div><span className="section-kicker">Публичный профиль</span><h2 id="account-profile-title">Настройте, как вас видит рынок</h2><p>Никнейм <strong>@{portfolio.handle}</strong> закреплён за аккаунтом. Фото будет видно в профиле и рейтинге.</p></div>
        </div>
        <form className="account-profile-form" onSubmit={saveProfile}>
          <label><span><UserRound size={15} /> Публичное имя</span><input value={displayName} minLength={2} maxLength={40} onChange={(event) => setDisplayName(event.target.value)} required /></label>
          <label><span>О себе <em>{bio.length}/280</em></span><textarea value={bio} maxLength={280} rows={4} placeholder="Какие темы вы знаете лучше всего?" onChange={(event) => setBio(event.target.value)} /></label>
          <label className="profile-visibility-toggle">
            <input type="checkbox" checked={isPublic} onChange={(event) => setIsPublic(event.target.checked)} />
            <span><i><Check size={12} /></i><span><strong><Eye size={14} /> Публичный профиль</strong><em>Другие участники увидят bio и статистику рассчитанных рынков.</em></span></span>
          </label>
          <div className="profile-form-footer">
            <span role="status" aria-live="polite">{profileFeedback}</span>
            <button className="button button-primary" type="submit" disabled={profilePending}><Save size={16} />{profilePending ? "Сохраняем…" : "Сохранить профиль"}</button>
          </div>
        </form>
      </section>

      <p className="sr-only" role="status" aria-live="polite">{notice}</p>
      {notice && <button type="button" className="portfolio-toast" onClick={() => setNotice("")}><span>{notice}</span><MoreHorizontal size={16} /></button>}
    </>
  );
}
