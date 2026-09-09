"use client";

import { useState, type FormEvent } from "react";
import { useRouter } from "next/navigation";
import { AdminClientApiError, changeUserBlock, promoteUserToAdmin } from "@/lib/admin-client-api";
import type { UserSummary } from "@/lib/admin-types";
import { formatVusdFromAtoms } from "@/lib/format";
import { useAdminI18n } from "@/i18n/provider";
import { Badge } from "./ui";
import { Icon } from "./icon";
import { LocalDateTime } from "./local-date-time";

const userStatus = {
  active: { label: "Активен", tone: "positive" as const },
  review: { label: "Проверка", tone: "warning" as const },
  blocked: { label: "Заблокирован", tone: "danger" as const },
};

export function UsersTable({ initialUsers, initialQuery = "", mockMode }: { initialUsers: UserSummary[]; initialQuery?: string; mockMode: boolean }) {
  const { locale, t } = useAdminI18n();
  const router = useRouter();
  const [users, setUsers] = useState(initialUsers);
  const [statusFilter, setStatusFilter] = useState<"all" | UserSummary["status"]>("all");
  const [editingId, setEditingId] = useState<string | null>(null);
  const [editingAction, setEditingAction] = useState<"block" | "unblock" | "promote-admin">("block");
  const [reason, setReason] = useState("");
  const [pendingId, setPendingId] = useState<string | null>(null);
  const [feedback, setFeedback] = useState<Record<string, { tone: "success" | "error"; text: string }>>({});
  const visibleUsers = users.filter((user) =>
    statusFilter === "all" || user.status === statusFilter);

  const beginAccessChange = (userId: string, action: typeof editingAction) => {
    setEditingId(userId);
    setEditingAction(action);
    setReason("");
    setFeedback((current) => { const next = { ...current }; delete next[userId]; return next; });
  };

  const cancelBlockChange = () => {
    setEditingId(null);
    setReason("");
  };

  const submitSearch = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    cancelBlockChange();
    const query = String(new FormData(event.currentTarget).get("q") ?? "").trim();
    router.push(query ? `/users?q=${encodeURIComponent(query)}` : "/users");
  };

  const changeAccess = async (user: UserSummary) => {
    const action = editingAction;
    const normalizedReason = reason.trim();
    if (normalizedReason.length < 5) {
      setFeedback((current) => ({ ...current, [user.id]: { tone: "error", text: t("Укажите содержательную причину") } }));
      return;
    }
    if (action === "block" && !window.confirm(t("Заблокировать {email}? Активные cookie-сессии будут отозваны.", { email: user.email }))) return;
    if (action === "promote-admin" && !window.confirm(t("Назначить {email} администратором? Он получит полный доступ к админке и сможет назначать других администраторов.", { email: user.email }))) return;
    setPendingId(user.id);
    setFeedback((current) => { const next = { ...current }; delete next[user.id]; return next; });
    try {
      if (mockMode) await new Promise((resolve) => window.setTimeout(resolve, 350));
      else if (action === "promote-admin") await promoteUserToAdmin(user.id, { reason: normalizedReason });
      else await changeUserBlock(user.id, action, { reason: normalizedReason });
      setUsers((current) => current.map((item) => item.id === user.id
        ? action === "promote-admin" ? { ...item, role: "Admin" } : { ...item, status: action === "block" ? "blocked" : "active" }
        : item));
      setEditingId(null);
      setReason("");
      setFeedback((current) => ({ ...current, [user.id]: { tone: "success", text: t(action === "promote-admin"
        ? "Администратор назначен. Для входа в админку ему нужно заново войти с email и паролем."
        : action === "block" ? "Заблокирован" : "Разблокирован") } }));
    } catch (error) {
      setFeedback((current) => ({ ...current, [user.id]: { tone: "error", text: t(error instanceof AdminClientApiError ? error.message : "Ошибка операции") } }));
    } finally {
      setPendingId(null);
    }
  };

  return (
    <>
      <div className="list-toolbar">
        <div className="segmented-control">
          {(["all", "active", "review", "blocked"] as const).map((status) => <button className={statusFilter === status ? "segmented-control__active" : ""} type="button" onClick={() => { setStatusFilter(status); cancelBlockChange(); }} key={status}>{t(status === "all" ? "Все" : userStatus[status].label)} <b>{status === "all" ? users.length : users.filter((user) => user.status === status).length}</b></button>)}
        </div>
        <div className="toolbar-actions"><form className="compact-search" action="/admin/users" onSubmit={submitSearch}><button className="compact-search__submit" type="submit" aria-label={t("Искать")}><Icon name="search" width={16} height={16} /></button><input name="q" defaultValue={initialQuery} onChange={cancelBlockChange} aria-label={t("Поиск пользователей")} placeholder={t("Email, имя или ID")} /></form></div>
      </div>
      <div className="table-scroll">
      <table className="data-table users-table">
        <thead><tr><th>{t("Пользователь")}</th><th>{t("Роль")}</th><th>{t("Статус")}</th><th>{t("Доступно")}</th><th>{t("В резерве")}</th><th>{t("Ордера")}</th><th>{t("Рынки")}</th><th>{t("Регистрация")}</th><th>{t("Сигнал")}</th><th>{t("Действие")}</th></tr></thead>
        <tbody>{visibleUsers.map((user) => {
          const rowFeedback = feedback[user.id];
          const editing = editingId === user.id;
          const admin = user.role === "Admin";
          const canPromote = user.role === "User" && user.passwordLoginEnabled && user.status !== "blocked";
          const actionLabel = editing && editingAction === "promote-admin" ? "Назначить администратором"
            : user.status === "blocked" ? "Разблокировать" : "Блокировать";
          return <tr key={user.id}>
            <td><div className="user-cell"><span className="avatar">{user.initials}</span><span><strong>{user.displayName}</strong><small>{user.email} · {user.id}</small></span></div></td>
            <td><Badge tone={admin ? "info" : "neutral"}>{t(admin ? "Администратор" : "Пользователь")}</Badge></td>
            <td><Badge tone={userStatus[user.status].tone} dot>{t(userStatus[user.status].label)}</Badge></td>
            <td><strong>{formatVusdFromAtoms(user.balanceAtoms, false, locale)}</strong></td>
            <td>{formatVusdFromAtoms(user.reservedAtoms, false, locale)}</td><td>{user.openOrders}</td><td>{user.markets}</td>
            <td><LocalDateTime value={user.joinedAt} /></td>
            <td>{user.flag ? <span className="risk-flag"><Icon name="flag" width={13} height={13} /> {t(user.flag)}</span> : <span className="muted-value">{t("Нет сигналов")}</span>}</td>
            <td><div className="user-action-cell">
              {editing ? <div className="user-action-editor">
                <input value={reason} maxLength={500} onChange={(event) => setReason(event.target.value)} aria-label={t("Причина операции · {action} · {email}", { action: t(actionLabel), email: user.email })} placeholder={t("Обязательная причина")} disabled={pendingId !== null} autoFocus />
                <div><button className="button button--ghost" type="button" onClick={cancelBlockChange} disabled={pendingId !== null}>{t("Отмена")}</button>
                  <button className={editingAction === "block" ? "button button--danger" : "button button--secondary"} type="button" onClick={() => void changeAccess(user)} disabled={pendingId !== null || reason.trim().length < 5}>{pendingId === user.id ? "…" : t("Подтвердить")}</button></div>
              </div> : !admin ? <>
                <button className={user.status === "blocked" ? "button button--secondary" : "button button--danger"} type="button" onClick={() => beginAccessChange(user.id, user.status === "blocked" ? "unblock" : "block")} disabled={pendingId !== null || editingId !== null}><Icon name={user.status === "blocked" ? "play" : "lock"} width={14} height={14} /> {t(actionLabel)}</button>
                <button className="button button--secondary" type="button" onClick={() => beginAccessChange(user.id, "promote-admin")} disabled={!canPromote || pendingId !== null || editingId !== null} title={!user.passwordLoginEnabled ? t("Для назначения нужен аккаунт с email и паролем. Вход администраторов через Google недоступен.") : user.status === "blocked" ? t("Перед назначением администратора разблокируйте пользователя") : undefined}>{t("Назначить администратором")}</button>
              </> : null}
              {rowFeedback ? <small className={"inline-feedback inline-feedback--" + rowFeedback.tone} role="status">{rowFeedback.text}</small> : null}
            </div></td>
          </tr>;
        })}</tbody>
        {!visibleUsers.length ? <tbody><tr><td colSpan={10}><div className="table-empty"><strong>{t("Пользователи не найдены")}</strong><span>{t("Измените статус или поисковый запрос.")}</span></div></td></tr></tbody> : null}
      </table>
      </div>
      <div className="table-footer"><span>{t("Показано {visible} из {total}", { visible: visibleUsers.length, total: users.length })}</span></div>
    </>
  );
}
