"use client";

import { FormEvent, useCallback, useEffect, useMemo, useState } from "react";
import { useAdminI18n } from "@/i18n/provider";
import * as liveSettings from "@/lib/admin-client-api";
import { AdminClientApiError, type AdminPermissionDefinition, type AdminRoleRow, type AdministratorRow, type WhiteLabelOption,
  } from "@/lib/admin-client-api";
import { createDemoSettings, type DemoSettingsSeed, type SettingsApi } from "@/lib/admin-settings-demo";
import { hasPermission } from "@/lib/auth-api";
import { useAdminSession } from "./admin-shell";
import { Badge } from "./ui";

type Feedback = { tone: "success" | "error"; text: string } | null;

const errorText = (error: unknown, fallback: string) => error instanceof AdminClientApiError ? error.message : fallback;

/**
 * Administrators & Permissions (ADR 0004). The super admin manages every white label's staff and assigns Owners;
 * an Owner or another administrator with `admins.manage` manages the staff of its own white label. The API enforces
 * every rule shown here; the page only hides what the session cannot do.
 */
export function AdministratorsWorkspace({ demo }: { demo?: DemoSettingsSeed }) {
  const [api] = useState<SettingsApi>(() => demo ? createDemoSettings(demo) : liveSettings);
  const { locale, t } = useAdminI18n();
  const session = useAdminSession();
  const canManage = hasPermission(session, "admins.manage");
  const isPlatform = session?.isPlatform === true;
  const [whiteLabels, setWhiteLabels] = useState<WhiteLabelOption[]>([]);
  const [scope, setScope] = useState<string>(isPlatform ? "" : session?.whiteLabelId ?? "");
  const [admins, setAdmins] = useState<AdministratorRow[]>([]);
  const [roles, setRoles] = useState<AdminRoleRow[]>([]);
  const [catalog, setCatalog] = useState<AdminPermissionDefinition[]>([]);
  const [loading, setLoading] = useState(true);
  const [feedback, setFeedback] = useState<Feedback>(null);
  const [passwordId, setPasswordId] = useState<string | null>(null);
  const [pending, setPending] = useState(false);
  const [roleDraft, setRoleDraft] = useState<{ id: string | null; name: string; permissions: string[] } | null>(null);
  const targetWhiteLabel = isPlatform ? scope || session?.whiteLabelId || "" : session?.whiteLabelId ?? "";
  const targetIsPlatform = whiteLabels.find((item) => item.id === targetWhiteLabel)?.isPlatform ?? isPlatform;

  const fetchAll = useCallback(() => Promise.all([
    api.getAdministrators(isPlatform ? scope || null : null),
    api.getAdminRoles(isPlatform ? scope || null : null),
    api.getAdminPermissions(),
    api.getWhiteLabelOptions(),
  ]), [api, isPlatform, scope]);

  const apply = useCallback(([adminRows, roleRows, permissions, options]: Awaited<ReturnType<typeof fetchAll>>) => {
    setAdmins(adminRows);
    setRoles(roleRows);
    setCatalog(permissions);
    setWhiteLabels(options);
  }, []);

  useEffect(() => {
    let cancelled = false;
    void fetchAll()
      .then((result) => { if (!cancelled) apply(result); })
      .catch((error: unknown) => { if (!cancelled) setFeedback({ tone: "error", text: errorText(error, "Не удалось загрузить администраторов") }); })
      .finally(() => { if (!cancelled) setLoading(false); });
    return () => { cancelled = true; };
  }, [apply, fetchAll]);

  const load = async () => apply(await fetchAll());

  const assignableRoles = useMemo(() => roles.filter((role) => role.assignable &&
    (role.isSystem ? !role.platformOnly || targetIsPlatform : role.whiteLabelId === targetWhiteLabel)), [roles, targetIsPlatform, targetWhiteLabel]);
  const roleName = (role: AdminRoleRow) => locale === "en" ? role.nameEn : role.name;
  const permissionName = (key: string) => {
    const definition = catalog.find((item) => item.key === key);
    return definition ? (locale === "en" ? definition.nameEn : definition.nameRu) : key;
  };
  const grantable = catalog.filter((item) => (targetIsPlatform || !item.platformOnly) && hasPermission(session, item.key));

  const run = async (action: () => Promise<unknown>, success: string) => {
    setPending(true);
    setFeedback(null);
    try {
      await action();
      setFeedback({ tone: "success", text: t(success) });
      await load();
    } catch (error) {
      setFeedback({ tone: "error", text: t(errorText(error, "Операция не выполнена")) });
    } finally {
      setPending(false);
    }
  };

  const create = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    const form = new FormData(event.currentTarget);
    const target = event.currentTarget;
    void run(async () => {
      await api.createAdministrator({
        email: String(form.get("email") ?? ""),
        displayName: String(form.get("displayName") ?? ""),
        password: String(form.get("password") ?? ""),
        roleId: String(form.get("roleId") ?? ""),
        whiteLabelId: isPlatform ? targetWhiteLabel || null : null,
      });
      target.reset();
    }, "Администратор создан");
  };

  const saveRole = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (!roleDraft) return;
    const input = { name: roleDraft.name, permissions: roleDraft.permissions };
    void run(async () => {
      if (roleDraft.id) await api.updateAdminRole(roleDraft.id, input);
      else await api.createAdminRole({ ...input, whiteLabelId: isPlatform ? targetWhiteLabel || null : null });
      setRoleDraft(null);
    }, roleDraft.id ? "Роль сохранена" : "Роль создана");
  };

  return (
    <div className="page-stack">
      <header className="page-header">
        <div>
          <div className="eyebrow">{t("White Label")}</div>
          <h1>{t("Администраторы и права")}</h1>
          <p>{t(isPlatform
            ? "Сотрудники всех White Label: владельцы, администраторы и роли с правами."
            : "Сотрудники вашего White Label и их права. Доступ к другим White Label закрыт.")}</p>
        </div>
      </header>

      {isPlatform ? (
        <section className="panel">
          <label className="ops-field">
            <span>{t("White Label")}</span>
            <select value={scope} disabled={pending} onChange={(event) => {
              setScope(event.target.value);
              setRoleDraft(null); setPasswordId(null); setFeedback(null);
              setLoading(true); setAdmins([]); setRoles([]);
            }} aria-label={t("White Label")}>
              <option value="">{t("Все White Label")}</option>
              {whiteLabels.map((option) => <option key={option.id} value={option.id}>{option.name}{option.isPlatform ? ` · ${t("платформа")}` : ""}</option>)}
            </select>
          </label>
        </section>
      ) : null}

      {feedback ? <p className={`inline-feedback inline-feedback--${feedback.tone}`} role="status">{feedback.text}</p> : null}

      <section className="panel">
        <div className="panel__header"><div><h2>{t("Сотрудники")}</h2><p>{t("Роль определяет доступные разделы; изменения действуют со следующего запроса.")}</p></div></div>
        <div className="table-scroll">
          <table className="data-table">
            <thead><tr><th>{t("Администратор")}</th><th>{t("White Label")}</th><th>{t("Роль")}</th><th>{t("Статус")}</th><th>{t("Действия")}</th></tr></thead>
            <tbody>
              {admins.map((admin) => (
                <tr key={admin.id}>
                  <td><strong>{admin.displayName}</strong><br /><small className="muted-value">{admin.email}</small></td>
                  <td>{admin.whiteLabelName}</td>
                  <td>
                    {admin.isSuperAdmin ? <Badge tone="info">SUPER_ADMIN</Badge> : null}{" "}
                    {canManage && !admin.isSelf && !admin.isSuperAdmin ? (
                      <select aria-label={t("Роль · {email}", { email: admin.email })} value={admin.roleId} disabled={pending}
                        onChange={(event) => void run(() => api.updateAdministrator(admin.id, { roleId: event.target.value }), "Роль изменена")}>
                        {roles.filter((role) => role.id === admin.roleId || (role.assignable &&
                          (role.isSystem ? !role.platformOnly || admin.isPlatform : role.whiteLabelId === admin.whiteLabelId)))
                          .map((role) => <option key={role.id} value={role.id}>{roleName(role)}</option>)}
                      </select>
                    ) : roles.find((role) => role.id === admin.roleId)?.[locale === "en" ? "nameEn" : "name"] ?? admin.roleName}
                  </td>
                  <td><Badge tone={admin.status === "Active" ? "positive" : "danger"} dot>{t(admin.status === "Active" ? "Активен" : "Отключён")}</Badge></td>
                  <td>
                    {canManage && !admin.isSelf && !admin.isSuperAdmin ? (
                      <button className={`button ${admin.status === "Active" ? "button--danger" : "button--secondary"}`} type="button" disabled={pending}
                        onClick={() => {
                          const disable = admin.status === "Active";
                          if (disable && !window.confirm(t("Отключить {email}? Его сессия завершится на следующем запросе.", { email: admin.email }))) return;
                          void run(() => api.updateAdministrator(admin.id, { status: disable ? "Disabled" : "Active" }), disable ? "Администратор отключён" : "Администратор включён");
                        }}>{t(admin.status === "Active" ? "Отключить" : "Включить")}</button>
                    ) : null}{" "}
                    {canManage && (admin.isSelf || !admin.isSuperAdmin) ? (
                      passwordId === admin.id ? <form onSubmit={event => {
                        event.preventDefault();
                        const form = event.currentTarget;
                        const password = String(new FormData(form).get("password") ?? "");
                        void run(async () => {
                          await api.resetAdministratorPassword(admin.id, password);
                          form.reset(); setPasswordId(null);
                        }, "Пароль изменён");
                      }}><label>{t("Новый пароль для {email}: минимум 10 символов, Aa, цифра и символ.", { email: admin.email })}
                        <input autoFocus type="password" name="password" minLength={10} autoComplete="new-password" required /></label>
                        <button className="button button--secondary" disabled={pending}>{t("Сохранить")}</button>
                        <button type="button" className="button button--ghost" disabled={pending} onClick={() => setPasswordId(null)}>{t("Отмена")}</button>
                      </form> : <button className="button button--ghost" type="button" disabled={pending} onClick={() => setPasswordId(admin.id)}>{t("Сменить пароль")}</button>
                    ) : null}
                  </td>
                </tr>
              ))}
              {!loading && admins.length === 0 ? <tr><td colSpan={5}><div className="table-empty"><strong>{t("Администраторов нет")}</strong></div></td></tr> : null}
            </tbody>
          </table>
        </div>
      </section>

      {canManage ? (
        <section className="panel">
          <div className="panel__header"><div><h2>{t("Новый администратор")}</h2><p>{t(isPlatform
            ? "Выберите White Label выше: сотрудник получит доступ только к нему. Владельца WL назначает только супер-админ."
            : "Сотрудник получит доступ только к вашему White Label.")}</p></div></div>
          <form className="ops-form" onSubmit={create}>
            <fieldset disabled={pending}>
              {isPlatform ? <p className="muted-value">{t("White Label: {name}", { name: whiteLabels.find((item) => item.id === targetWhiteLabel)?.name ?? "Premarex" })}</p> : null}
              <label className="ops-field"><span>{t("Email")}</span><input name="email" type="email" required maxLength={320} autoComplete="off" /></label>
              <label className="ops-field"><span>{t("Имя")}</span><input name="displayName" required minLength={2} maxLength={80} /></label>
              <label className="ops-field"><span>{t("Пароль")}</span><input name="password" type="password" required minLength={10} autoComplete="new-password" /></label>
              <label className="ops-field"><span>{t("Роль")}</span>
                <select name="roleId" required>{assignableRoles.map((role) => <option key={role.id} value={role.id}>{roleName(role)}</option>)}</select>
              </label>
              <button className="button button--primary" type="submit">{t("Создать администратора")}</button>
            </fieldset>
          </form>
        </section>
      ) : null}

      <section className="panel">
        <div className="panel__header">
          <div><h2>{t("Роли и права")}</h2><p>{t("Системные роли одинаковы для всех White Label. Свои роли принадлежат одному White Label.")}</p></div>
          {canManage && (!isPlatform || targetWhiteLabel) ? <button className="button button--secondary" type="button" onClick={() => setRoleDraft({ id: null, name: "", permissions: [] })}>{t("Создать роль")}</button> : null}
        </div>
        <div className="table-scroll">
          <table className="data-table">
            <thead><tr><th>{t("Роль")}</th><th>{t("Права")}</th><th>{t("Действия")}</th></tr></thead>
            <tbody>
              {roles.map((role) => (
                <tr key={role.id}>
                  <td><strong>{roleName(role)}</strong><br /><small className="muted-value">{t(role.isSystem ? "Системная роль" : "Своя роль · {name}", { name: role.whiteLabelName ?? "" })}</small></td>
                  <td><small>{role.permissions.map(permissionName).join(", ")}</small></td>
                  <td>{canManage && !role.isSystem ? <>
                    <button className="button button--ghost" type="button" onClick={() => setRoleDraft({ id: role.id, name: role.name, permissions: role.permissions })}>{t("Изменить")}</button>{" "}
                    <button className="button button--danger" type="button" disabled={pending} onClick={() => {
                      if (window.confirm(t("Удалить роль «{name}»?", { name: role.name }))) void run(() => api.deleteAdminRole(role.id), "Роль удалена");
                    }}>{t("Удалить")}</button>
                  </> : null}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
        {roleDraft ? (
          <form className="ops-form" onSubmit={saveRole}>
            <fieldset disabled={pending}>
              <label className="ops-field"><span>{t("Название роли")}</span>
                <input value={roleDraft.name} required minLength={2} maxLength={80} onChange={(event) => setRoleDraft({ ...roleDraft, name: event.target.value })} /></label>
              <div className="ops-field"><span>{t("Права")}</span>
                {grantable.map((item) => (
                  <label key={item.key} className="checkbox-row">
                    <input type="checkbox" checked={roleDraft.permissions.includes(item.key)} onChange={(event) => setRoleDraft({
                      ...roleDraft,
                      permissions: event.target.checked ? [...roleDraft.permissions, item.key] : roleDraft.permissions.filter((key) => key !== item.key),
                    })} /> {locale === "en" ? item.nameEn : item.nameRu}
                  </label>
                ))}
              </div>
              <div><button className="button button--primary" type="submit">{t("Сохранить роль")}</button>{" "}
                <button className="button button--ghost" type="button" onClick={() => setRoleDraft(null)}>{t("Отмена")}</button></div>
            </fieldset>
          </form>
        ) : null}
      </section>
    </div>
  );
}
