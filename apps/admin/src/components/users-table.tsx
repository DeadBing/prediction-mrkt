"use client";

import { useState } from "react";
import { AdminClientApiError, changeUserBlock } from "@/lib/admin-client-api";
import type { UserSummary } from "@/lib/admin-types";
import { formatVusdFromAtoms } from "@/lib/format";
import { Badge } from "./ui";
import { Icon } from "./icon";
import { LocalDateTime } from "./local-date-time";

const userStatus = {
  active: { label: "Активен", tone: "positive" as const },
  review: { label: "Проверка", tone: "warning" as const },
  blocked: { label: "Заблокирован", tone: "danger" as const },
};

export function UsersTable({ initialUsers, mockMode }: { initialUsers: UserSummary[]; mockMode: boolean }) {
  const [users, setUsers] = useState(initialUsers);
  const [statusFilter, setStatusFilter] = useState<"all" | UserSummary["status"]>("all");
  const [query, setQuery] = useState("");
  const [editingId, setEditingId] = useState<string | null>(null);
  const [reason, setReason] = useState("");
  const [pendingId, setPendingId] = useState<string | null>(null);
  const [feedback, setFeedback] = useState<Record<string, { tone: "success" | "error"; text: string }>>({});
  const normalizedQuery = query.trim().toLocaleLowerCase("ru-RU");
  const visibleUsers = users.filter((user) =>
    (statusFilter === "all" || user.status === statusFilter) &&
    (!normalizedQuery || `${user.displayName} ${user.email} ${user.id}`.toLocaleLowerCase("ru-RU").includes(normalizedQuery)));

  const beginBlockChange = (userId: string) => {
    setEditingId(userId);
    setReason("");
    setFeedback((current) => { const next = { ...current }; delete next[userId]; return next; });
  };

  const cancelBlockChange = () => {
    setEditingId(null);
    setReason("");
  };

  const changeBlock = async (user: UserSummary) => {
    const action = user.status === "blocked" ? "unblock" : "block";
    const normalizedReason = reason.trim();
    if (normalizedReason.length < 5) {
      setFeedback((current) => ({ ...current, [user.id]: { tone: "error", text: "Укажите содержательную причину" } }));
      return;
    }
    if (action === "block" && !window.confirm(`Заблокировать ${user.email}? Активные cookie-сессии будут отозваны.`)) return;
    setPendingId(user.id);
    setFeedback((current) => { const next = { ...current }; delete next[user.id]; return next; });
    try {
      if (mockMode) await new Promise((resolve) => window.setTimeout(resolve, 350));
      else await changeUserBlock(user.id, action, { reason: normalizedReason });
      setUsers((current) => current.map((item) => item.id === user.id ? { ...item, status: action === "block" ? "blocked" : "active" } : item));
      setEditingId(null);
      setReason("");
      setFeedback((current) => ({ ...current, [user.id]: { tone: "success", text: action === "block" ? "Заблокирован" : "Разблокирован" } }));
    } catch (error) {
      setFeedback((current) => ({ ...current, [user.id]: { tone: "error", text: error instanceof AdminClientApiError ? error.message : "Ошибка операции" } }));
    } finally {
      setPendingId(null);
    }
  };

  return (
    <>
      <div className="list-toolbar">
        <div className="segmented-control">
          {(["all", "active", "review", "blocked"] as const).map((status) => <button className={statusFilter === status ? "segmented-control__active" : ""} type="button" onClick={() => { setStatusFilter(status); cancelBlockChange(); }} key={status}>{status === "all" ? "Все" : userStatus[status].label} <b>{status === "all" ? users.length : users.filter((user) => user.status === status).length}</b></button>)}
        </div>
        <div className="toolbar-actions"><label className="compact-search"><Icon name="search" width={16} height={16} /><input value={query} onChange={(event) => { setQuery(event.target.value); cancelBlockChange(); }} aria-label="Поиск пользователей" placeholder="Email, имя или ID" /></label></div>
      </div>
      <div className="table-scroll">
      <table className="data-table users-table">
        <thead><tr><th>Пользователь</th><th>Статус</th><th>Доступно</th><th>В резерве</th><th>Ордера</th><th>Рынки</th><th>Регистрация</th><th>Сигнал</th><th>Действие</th></tr></thead>
        <tbody>{visibleUsers.map((user) => {
          const rowFeedback = feedback[user.id];
          const editing = editingId === user.id;
          const actionLabel = user.status === "blocked" ? "Разблокировать" : "Блокировать";
          return <tr key={user.id}><td><div className="user-cell"><span className="avatar">{user.initials}</span><span><strong>{user.displayName}</strong><small>{user.email} · {user.id}</small></span></div></td><td><Badge tone={userStatus[user.status].tone} dot>{userStatus[user.status].label}</Badge></td><td><strong>{formatVusdFromAtoms(user.balanceAtoms)}</strong></td><td>{formatVusdFromAtoms(user.reservedAtoms)}</td><td>{user.openOrders}</td><td>{user.markets}</td><td><LocalDateTime value={user.joinedAt} /></td><td>{user.flag ? <span className="risk-flag"><Icon name="flag" width={13} height={13} /> {user.flag}</span> : <span className="muted-value">Нет сигналов</span>}</td><td><div className="user-action-cell">{editing ? <div className="user-action-editor"><input value={reason} maxLength={500} onChange={(event) => setReason(event.target.value)} aria-label={`Причина: ${actionLabel.toLocaleLowerCase("ru-RU")} ${user.email}`} placeholder="Обязательная причина" disabled={pendingId !== null} autoFocus /><div><button className="button button--ghost" type="button" onClick={cancelBlockChange} disabled={pendingId !== null}>Отмена</button><button className={`button ${user.status === "blocked" ? "button--secondary" : "button--danger"}`} type="button" onClick={() => void changeBlock(user)} disabled={pendingId !== null || reason.trim().length < 5}>{pendingId === user.id ? <span className={user.status === "blocked" ? "button-spinner button-spinner--dark" : "button-spinner"} /> : null}{pendingId === user.id ? "…" : "Подтвердить"}</button></div></div> : <button className={`button ${user.status === "blocked" ? "button--secondary" : "button--danger"}`} type="button" onClick={() => beginBlockChange(user.id)} disabled={pendingId !== null || editingId !== null}><Icon name={user.status === "blocked" ? "play" : "lock"} width={14} height={14} /> {actionLabel}</button>}{rowFeedback ? <small className={`inline-feedback inline-feedback--${rowFeedback.tone}`} role="status">{rowFeedback.text}</small> : null}</div></td></tr>;
        })}</tbody>
      </table>
      </div>
      <div className="table-footer"><span>Показано {visibleUsers.length} из {users.length}</span></div>
    </>
  );
}
