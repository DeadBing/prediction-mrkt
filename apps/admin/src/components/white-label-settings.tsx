"use client";

import Image from "next/image";
import { useRouter } from "next/navigation";
import { useEffect, useRef, useState, type CSSProperties } from "react";
import {
  AdminClientApiError,
  getWhiteLabel,
  saveWhiteLabelColorScheme,
  updateWhiteLabel,
  uploadWhiteLabelMedia,
} from "@/lib/admin-client-api";
import type {
  WhiteLabelAsset,
  WhiteLabelColorSchemeSummary,
  WhiteLabelMode,
  WhiteLabelPalette,
  WhiteLabelSummary,
} from "@/lib/admin-types";
import { useAdminI18n } from "@/i18n/provider";
import { Badge } from "./ui";
import { Icon } from "./icon";

/** Mirrors `headerBackgroundToken` in `apps/web/lib/white-label.ts`: an optional override stored in `extraTokens`. */
const headerBackgroundToken = "--header-bg";
const allowedImageTypes = new Set(["image/jpeg", "image/png", "image/webp", "image/gif"]);
const maxImageBytes = 5 * 1024 * 1024;
const maxNameLength = 120;
const maxEmailLength = 320;
const hexPattern = /^#([0-9a-f]{3}|[0-9a-f]{6})$/i;
const modes: WhiteLabelMode[] = ["Dark", "Light"];

/** The platform's own palettes from `apps/web/app/globals.css`, used to start a theme the brand does not have yet. */
const platformPalettes: Record<WhiteLabelMode, WhiteLabelPalette> = {
  Dark: {
    background: "#080b0d", backgroundSoft: "#0d1114", surface: "#111619", surfaceRaised: "#151b1f", border: "#263036",
    textPrimary: "#f1f4ed", textMuted: "#8d9a9f", accent: "#c9ff65", accentHover: "#d7ff8b", accentContrast: "#0a1005",
    positive: "#bbd78e", negative: "#ff7474", warning: "#ffb86b", info: "#6ee7ff",
  },
  Light: {
    background: "#f3f5f0", backgroundSoft: "#e8ece4", surface: "#ffffff", surfaceRaised: "#f7f9f4", border: "#d3d9d0",
    textPrimary: "#141a16", textMuted: "#5b675f", accent: "#c9ff65", accentHover: "#d7ff8b", accentContrast: "#0a1005",
    positive: "#4a6b1c", negative: "#b42323", warning: "#9a4f00", info: "#08758a",
  },
};

const tokenGroups: Array<{ title: string; hint?: string; tokens: Array<{ key: keyof WhiteLabelPalette; label: string }> }> = [
  {
    title: "Фон и поверхности",
    tokens: [
      { key: "background", label: "Фон страницы" },
      { key: "backgroundSoft", label: "Мягкий фон" },
      { key: "surface", label: "Карточки" },
      { key: "surfaceRaised", label: "Приподнятые карточки" },
      { key: "border", label: "Границы" },
    ],
  },
  {
    title: "Текст",
    tokens: [
      { key: "textPrimary", label: "Основной текст" },
      { key: "textMuted", label: "Второстепенный текст" },
    ],
  },
  {
    title: "Кнопки и акцент",
    tokens: [
      { key: "accent", label: "Кнопки и акцент" },
      { key: "accentHover", label: "Кнопки при наведении" },
      { key: "accentContrast", label: "Текст на кнопках" },
    ],
  },
  {
    title: "Смысловые цвета",
    hint: "Рост, падение и предупреждения должны сохранять смысл на любом бренде. Меняйте их, только если стандартные плохо читаются на фоне бренда.",
    tokens: [
      { key: "positive", label: "Рост и успех" },
      { key: "negative", label: "Падение и ошибка" },
      { key: "warning", label: "Предупреждение" },
      { key: "info", label: "Информация" },
    ],
  },
];

const assets: Array<{ asset: WhiteLabelAsset; field: "logoUrl" | "logoDarkUrl" | "faviconUrl"; label: string; hint: string }> = [
  { asset: "logo", field: "logoUrl", label: "Логотип", hint: "Основной логотип бренда. Показывается в шапке на светлом фоне." },
  { asset: "logo-dark", field: "logoDarkUrl", label: "Логотип для тёмной темы", hint: "Необязательно. Без него на тёмном фоне показывается основной логотип." },
  { asset: "favicon", field: "faviconUrl", label: "Favicon", hint: "Иконка вкладки браузера. Лучше квадратная, от 64×64 px." },
];

interface BrandFields {
  name: string;
  supportEmail: string;
  defaultLocale: string;
  logoUrl: string;
  logoDarkUrl: string;
  faviconUrl: string;
}

interface SchemeDraft {
  name: string;
  palette: WhiteLabelPalette;
  headerBackground: string;
  /** Overrides other than the header background, carried through a save untouched. */
  otherTokens: Record<string, string>;
}

type Schemes = Record<WhiteLabelMode, SchemeDraft | null>;
type UploadState = { status: "idle" } | { status: "pending" } | { status: "error"; message: string };
type Feedback = { tone: "success" | "error" | "pending"; text: string };

const brandFieldsOf = (brand: WhiteLabelSummary): BrandFields => ({
  name: brand.name,
  supportEmail: brand.supportEmail ?? "",
  defaultLocale: brand.defaultLocale,
  logoUrl: brand.logoUrl ?? "",
  logoDarkUrl: brand.logoDarkUrl ?? "",
  faviconUrl: brand.faviconUrl ?? "",
});

const schemeDraftOf = (scheme: WhiteLabelColorSchemeSummary): SchemeDraft => {
  const { [headerBackgroundToken]: headerBackground = "", ...otherTokens } = scheme.extraTokens ?? {};
  return { name: scheme.name, palette: { ...scheme.palette }, headerBackground, otherTokens };
};

const schemesOf = (brand: WhiteLabelSummary): Schemes => {
  const find = (mode: WhiteLabelMode) => brand.colorSchemes.find((scheme) => scheme.mode === mode);
  const dark = find("Dark");
  const light = find("Light");
  return { Dark: dark ? schemeDraftOf(dark) : null, Light: light ? schemeDraftOf(light) : null };
};

const normalizeHex = (value: string) => {
  const hex = value.trim().toLowerCase();
  return hex.length === 4 ? `#${hex[1]}${hex[1]}${hex[2]}${hex[2]}${hex[3]}${hex[3]}` : hex;
};

const sameJson = (left: unknown, right: unknown) => JSON.stringify(left) === JSON.stringify(right);

export function WhiteLabelSettings({ brand, mockMode }: { brand: WhiteLabelSummary; mockMode: boolean }) {
  const router = useRouter();
  const { t } = useAdminI18n();
  const [fields, setFields] = useState<BrandFields>(() => brandFieldsOf(brand));
  const [savedFields, setSavedFields] = useState<BrandFields>(() => brandFieldsOf(brand));
  const [schemes, setSchemes] = useState<Schemes>(() => schemesOf(brand));
  const [savedSchemes, setSavedSchemes] = useState<Schemes>(() => schemesOf(brand));
  const [mode, setMode] = useState<WhiteLabelMode>(() => brand.colorSchemes[0]?.mode ?? "Dark");
  const [uploads, setUploads] = useState<Record<WhiteLabelAsset, UploadState>>({
    logo: { status: "idle" }, "logo-dark": { status: "idle" }, favicon: { status: "idle" },
  });
  const [saving, setSaving] = useState(false);
  const [feedback, setFeedback] = useState<Feedback | null>(null);
  const objectUrls = useRef<string[]>([]);

  const brandDirty = !sameJson(fields, savedFields);
  const dirtyModes = modes.filter((candidate) => schemes[candidate] && !sameJson(schemes[candidate], savedSchemes[candidate]));
  const dirty = brandDirty || dirtyModes.length > 0;
  const anyUploadPending = Object.values(uploads).some((state) => state.status === "pending");
  const scheme = schemes[mode];

  useEffect(() => {
    if (!dirty) return;
    const warn = (event: BeforeUnloadEvent) => event.preventDefault();
    window.addEventListener("beforeunload", warn);
    return () => window.removeEventListener("beforeunload", warn);
  }, [dirty]);

  useEffect(() => () => objectUrls.current.forEach((url) => URL.revokeObjectURL(url)), []);

  const setField = <K extends keyof BrandFields>(key: K, value: BrandFields[K]) => {
    setFields((current) => ({ ...current, [key]: value }));
    setFeedback(null);
  };

  const updateScheme = (change: (draft: SchemeDraft) => SchemeDraft) => {
    setSchemes((current) => (current[mode] ? { ...current, [mode]: change(current[mode]!) } : current));
    setFeedback(null);
  };

  const addScheme = (target: WhiteLabelMode) => {
    const source = schemes[target === "Dark" ? "Light" : "Dark"];
    setSchemes((current) => ({
      ...current,
      [target]: {
        name: `${fields.name.trim() || brand.name} ${target === "Dark" ? "dark" : "light"}`.slice(0, maxNameLength),
        palette: { ...platformPalettes[target] },
        headerBackground: "",
        otherTokens: source ? { ...source.otherTokens } : {},
      },
    }));
    setMode(target);
    setFeedback(null);
  };

  const upload = async (asset: WhiteLabelAsset, field: keyof BrandFields, file: File | null) => {
    if (!file) return;
    if (!allowedImageTypes.has(file.type)) {
      setUploads((current) => ({ ...current, [asset]: { status: "error", message: t("Поддерживаются только JPEG, PNG, WebP и GIF.") } }));
      return;
    }
    if (file.size > maxImageBytes) {
      setUploads((current) => ({ ...current, [asset]: { status: "error", message: t("Изображение превышает лимит 5 МиБ") } }));
      return;
    }

    setUploads((current) => ({ ...current, [asset]: { status: "pending" } }));
    try {
      let url: string;
      if (mockMode) {
        url = URL.createObjectURL(file);
        objectUrls.current.push(url);
      } else {
        url = (await uploadWhiteLabelMedia(brand.id, asset, file)).mediaUrl;
      }
      setField(field, url);
      setUploads((current) => ({ ...current, [asset]: { status: "idle" } }));
    } catch (error) {
      const message = error instanceof AdminClientApiError ? error.message : "Не удалось загрузить файл";
      setUploads((current) => ({ ...current, [asset]: { status: "error", message: t(message) } }));
    }
  };

  const validate = (): string | null => {
    const name = fields.name.trim();
    if (!name) return "Укажите название бренда.";
    if (name.length > maxNameLength) return "Название бренда должно быть не длиннее 120 символов.";
    const email = fields.supportEmail.trim();
    if (email && (email.length > maxEmailLength || !email.includes("@"))) return "Email поддержки указан неверно";
    for (const candidate of dirtyModes) {
      const draft = schemes[candidate]!;
      if (!draft.name.trim()) return "Укажите название палитры.";
      if (Object.values(draft.palette).some((color) => !hexPattern.test(color.trim()))) return "Каждый цвет должен быть в формате #RRGGBB.";
      if (draft.headerBackground.trim() && !hexPattern.test(draft.headerBackground.trim())) return "Каждый цвет должен быть в формате #RRGGBB.";
    }
    return null;
  };

  const save = async () => {
    const problem = validate();
    if (problem) {
      setFeedback({ tone: "error", text: t(problem) });
      return;
    }

    setSaving(true);
    setFeedback({ tone: "pending", text: t("Сохраняем…") });
    try {
      if (brandDirty) {
        if (mockMode) await new Promise((resolve) => window.setTimeout(resolve, 350));
        else {
          // The update replaces the whole tenant, so the host and status are re-read right before it: a page that was
          // open while another operator published or suspended the brand must not silently undo that.
          const current = await getWhiteLabel(brand.id);
          await updateWhiteLabel(brand.id, {
            name: fields.name.trim(),
            host: current.host,
            status: current.status,
            defaultLocale: fields.defaultLocale,
            logoUrl: fields.logoUrl.trim() || null,
            logoDarkUrl: fields.logoDarkUrl.trim() || null,
            faviconUrl: fields.faviconUrl.trim() || null,
            supportEmail: fields.supportEmail.trim() || null,
          });
        }
        setSavedFields(fields);
      }

      for (const candidate of dirtyModes) {
        const draft = schemes[candidate]!;
        const palette = Object.fromEntries(
          Object.entries(draft.palette).map(([key, color]) => [key, normalizeHex(color)]),
        ) as unknown as WhiteLabelPalette;
        const headerBackground = draft.headerBackground.trim();
        const extraTokens = { ...draft.otherTokens, ...(headerBackground ? { [headerBackgroundToken]: normalizeHex(headerBackground) } : {}) };
        const normalized: SchemeDraft = { ...draft, name: draft.name.trim(), palette, headerBackground: headerBackground ? normalizeHex(headerBackground) : "" };
        if (mockMode) await new Promise((resolve) => window.setTimeout(resolve, 200));
        else {
          await saveWhiteLabelColorScheme(brand.id, {
            mode: candidate,
            name: normalized.name,
            palette,
            extraTokens: Object.keys(extraTokens).length ? extraTokens : null,
          });
        }
        setSchemes((current) => ({ ...current, [candidate]: normalized }));
        setSavedSchemes((current) => ({ ...current, [candidate]: normalized }));
      }

      setFeedback({ tone: "success", text: t(mockMode ? "Mock: настройки сохранены только в браузере" : "Настройки бренда сохранены") });
      if (!mockMode) router.refresh();
    } catch (error) {
      const message = error instanceof AdminClientApiError ? error.message : "Не удалось сохранить настройки бренда";
      setFeedback({ tone: "error", text: `${t(message)} ${t("Несохранённые изменения остались в форме.")}` });
    } finally {
      setSaving(false);
    }
  };

  const reset = () => {
    setFields(savedFields);
    setSchemes(savedSchemes);
    setUploads({ logo: { status: "idle" }, "logo-dark": { status: "idle" }, favicon: { status: "idle" } });
    setFeedback(null);
  };

  const previewPalette = scheme?.palette ?? platformPalettes[mode];
  const previewColor = (color: string) => (hexPattern.test(color.trim()) ? normalizeHex(color) : undefined);
  const previewLogo = mode === "Light" ? fields.logoUrl : fields.logoDarkUrl || fields.logoUrl;
  const previewStyle = {
    "--wl-bg": previewColor(previewPalette.background),
    "--wl-bg-soft": previewColor(previewPalette.backgroundSoft),
    "--wl-panel": previewColor(previewPalette.surface),
    "--wl-panel-raised": previewColor(previewPalette.surfaceRaised),
    "--wl-line": previewColor(previewPalette.border),
    "--wl-text": previewColor(previewPalette.textPrimary),
    "--wl-muted": previewColor(previewPalette.textMuted),
    "--wl-accent": previewColor(previewPalette.accent),
    "--wl-accent-hover": previewColor(previewPalette.accentHover),
    "--wl-on-accent": previewColor(previewPalette.accentContrast),
    "--wl-positive": previewColor(previewPalette.positive),
    "--wl-negative": previewColor(previewPalette.negative),
    "--wl-header-bg": previewColor(scheme?.headerBackground ?? "") ?? previewColor(previewPalette.background),
  } as CSSProperties;

  return (
    <div className="wl-settings">
      <div className="wl-settings__form">
        <section className="panel form-section">
          <div className="form-section__heading"><span>01</span><div><h2>{t("Бренд")}</h2><p>{t("Название и контакты, которые видят посетители бренда.")}</p></div></div>
          <div className="field-grid">
            <label className="field">
              <span>{t("Название бренда")}</span>
              <input value={fields.name} maxLength={maxNameLength} onChange={(event) => setField("name", event.target.value)} disabled={saving} />
              <small>{t("Показывается в шапке, футере, заголовке вкладки и превью ссылок.")}</small>
            </label>
            <label className="field">
              <span>{t("Email поддержки")}</span>
              <input type="email" value={fields.supportEmail} maxLength={maxEmailLength} placeholder="support@brand.example" onChange={(event) => setField("supportEmail", event.target.value)} disabled={saving} />
              <small>{t("Необязательно.")}</small>
            </label>
          </div>
          <label className="field">
            <span>{t("Язык по умолчанию")}</span>
            <select value={fields.defaultLocale} onChange={(event) => setField("defaultLocale", event.target.value)} disabled={saving}>
              <option value="ru">{t("Русский")}</option>
              <option value="en">{t("Английский")}</option>
            </select>
            <small>{t("Язык, с которым посетитель впервые открывает бренд.")}</small>
          </label>
        </section>

        <section className="panel form-section">
          <div className="form-section__heading"><span>02</span><div><h2>{t("Логотип и иконка")}</h2><p>{t("JPEG, PNG, WebP или GIF · не более 5 МиБ. Файл применяется к бренду после сохранения.")}</p></div></div>
          <div className="wl-assets">
            {assets.map(({ asset, field, label, hint }) => {
              const url = fields[field];
              const state = uploads[asset];
              return (
                <div className="wl-asset" key={asset}>
                  <div className={`wl-asset__preview ${asset === "logo-dark" ? "wl-asset__preview--dark" : ""}`}>
                    {url ? <Image src={url} alt={t(label)} width={160} height={64} unoptimized /> : <Icon name="archive" width={22} height={22} />}
                  </div>
                  <div className="wl-asset__copy">
                    <div>
                      <strong>{t(label)}</strong>
                      {state.status === "pending" ? <Badge tone="info">{t("Загрузка…")}</Badge> : url !== savedFields[field] ? <Badge tone="warning">{t("Не сохранено")}</Badge> : url ? <Badge tone="positive">{t("Загружено")}</Badge> : <Badge>{t("Нет файла")}</Badge>}
                    </div>
                    <small>{t(hint)}</small>
                    {state.status === "error" ? <span className="field-error" role="alert">{state.message}</span> : null}
                  </div>
                  <div className="wl-asset__actions">
                    <label className={`button button--secondary ${saving || state.status === "pending" ? "button--disabled" : ""}`}>
                      <Icon name="arrow-up" width={15} height={15} /> {t(url ? "Заменить" : "Загрузить")}
                      <input
                        className="wl-asset__input"
                        type="file"
                        accept="image/jpeg,image/png,image/webp,image/gif"
                        disabled={saving || state.status === "pending"}
                        onChange={(event) => {
                          void upload(asset, field, event.target.files?.[0] ?? null);
                          event.target.value = "";
                        }}
                        aria-label={t(label)}
                      />
                    </label>
                    {url ? <button className="button button--ghost" type="button" onClick={() => setField(field, "")} disabled={saving}>{t("Убрать")}</button> : null}
                  </div>
                </div>
              );
            })}
          </div>
        </section>

        <section className="panel form-section">
          <div className="form-section__heading">
            <span>03</span>
            <div><h2>{t("Цветовая схема")}</h2><p>{t("Бренд может иметь тёмную и светлую палитру. Посетитель видит ту, что подходит его теме.")}</p></div>
          </div>
          <div className="segmented-control wl-modes" role="tablist">
            {modes.map((candidate) => (
              <button
                key={candidate}
                type="button"
                role="tab"
                aria-selected={mode === candidate}
                className={mode === candidate ? "segmented-control__active" : ""}
                onClick={() => setMode(candidate)}
              >
                {t(candidate === "Dark" ? "Тёмная тема" : "Светлая тема")}
                {schemes[candidate] ? null : <b>{t("нет")}</b>}
                {dirtyModes.includes(candidate) ? <b>•</b> : null}
              </button>
            ))}
          </div>

          {scheme ? (
            <>
              <div className="field-grid">
                <label className="field">
                  <span>{t("Название палитры")}</span>
                  <input value={scheme.name} maxLength={maxNameLength} onChange={(event) => updateScheme((draft) => ({ ...draft, name: event.target.value }))} disabled={saving} />
                  <small>{t("Видно только операторам.")}</small>
                </label>
                <ColorField
                  label={t("Фон шапки")}
                  value={scheme.headerBackground}
                  placeholder={t("как фон страницы")}
                  fallback={scheme.palette.background}
                  hint={t("Необязательно. Пусто — шапка в цвет фона страницы.")}
                  disabled={saving}
                  onChange={(value) => updateScheme((draft) => ({ ...draft, headerBackground: value }))}
                  onClear={() => updateScheme((draft) => ({ ...draft, headerBackground: "" }))}
                  clearLabel={t("Сбросить")}
                />
              </div>
              {tokenGroups.map((group) => (
                <div className="wl-token-group" key={group.title}>
                  <h3>{t(group.title)}</h3>
                  {group.hint ? <p>{t(group.hint)}</p> : null}
                  <div className="wl-token-grid">
                    {group.tokens.map((token) => (
                      <ColorField
                        key={token.key}
                        label={t(token.label)}
                        value={scheme.palette[token.key]}
                        disabled={saving}
                        onChange={(value) => updateScheme((draft) => ({ ...draft, palette: { ...draft.palette, [token.key]: value } }))}
                      />
                    ))}
                  </div>
                </div>
              ))}
              {Object.keys(scheme.otherTokens).length ? (
                <small className="wl-muted">{t("Дополнительные переменные палитры сохраняются без изменений · {count}", { count: Object.keys(scheme.otherTokens).length })}</small>
              ) : null}
            </>
          ) : (
            <div className="wl-empty-scheme">
              <p>{t(mode === "Dark" ? "У бренда нет тёмной палитры." : "У бренда нет светлой палитры.")}</p>
              <button className="button button--secondary" type="button" onClick={() => addScheme(mode)} disabled={saving}>
                <Icon name="plus" width={15} height={15} /> {t(mode === "Dark" ? "Добавить тёмную палитру" : "Добавить светлую палитру")}
              </button>
              <small>{t("Палитра начнётся с цветов платформы. Её можно будет изменить до сохранения.")}</small>
            </div>
          )}
        </section>

        <div className="wl-savebar">
          <span>{dirty ? t("Есть несохранённые изменения") : t("Все изменения сохранены")}</span>
          <div>
            <button className="button button--ghost" type="button" onClick={reset} disabled={!dirty || saving}>{t("Отменить изменения")}</button>
            <button className="button button--primary" type="button" onClick={() => void save()} disabled={!dirty || saving || anyUploadPending}>
              {saving ? <span className="button-spinner" /> : <Icon name="check" width={16} height={16} />} {t(saving ? "Сохраняем…" : "Сохранить")}
            </button>
          </div>
        </div>
        {feedback ? (
          <div className={`action-feedback action-feedback--${feedback.tone} wl-feedback`} role="status">
            <Icon name={feedback.tone === "success" ? "check" : feedback.tone === "error" ? "flag" : "refresh"} width={16} height={16} />
            <span>{feedback.text}</span>
          </div>
        ) : null}
        {brand.status === "Active" ? <p className="wl-muted">{t("Бренд опубликован: изменения увидят посетители сразу после сохранения.")}</p> : null}
      </div>

      <aside className="wizard-preview wl-settings__preview">
        <span className="wizard-preview__label"><Icon name="eye" width={15} height={15} /> {t("Предпросмотр")} · {t(mode === "Dark" ? "Тёмная тема" : "Светлая тема")}</span>
        <div className="wl-preview" style={previewStyle}>
          <div className="wl-preview__header">
            {previewLogo ? <Image src={previewLogo} alt="" width={96} height={28} unoptimized /> : <span className="wl-preview__mark">{(fields.name.trim() || brand.name).slice(0, 1).toUpperCase()}</span>}
            <strong>{fields.name.trim() || brand.name}</strong>
            <span className="wl-preview__cta">{t("Войти")}</span>
          </div>
          <div className="wl-preview__body">
            <small>{t("Популярные рынки")}</small>
            <div className="wl-preview__card">
              <span>{t("Биткоин выше $120 000 к концу месяца?")}</span>
              <div className="wl-preview__outcomes">
                <em className="wl-preview__up">{t("Да")} 0.62</em>
                <em className="wl-preview__down">{t("Нет")} 0.38</em>
              </div>
              <button type="button" tabIndex={-1}>{t("Купить")}</button>
            </div>
            <div className="wl-preview__card wl-preview__card--raised"><small>{t("Объём за 24 ч")}</small><b>12 480 VUSD</b></div>
          </div>
        </div>
        {!scheme ? <small className="wl-muted">{t("Показаны цвета платформы: у бренда нет палитры для этой темы.")}</small> : null}
        {fields.faviconUrl ? (
          <div className="wl-preview__tab"><Image src={fields.faviconUrl} alt="" width={16} height={16} unoptimized /><span>{fields.name.trim() || brand.name}</span></div>
        ) : null}
      </aside>
    </div>
  );
}

function ColorField({
  label,
  value,
  hint,
  placeholder,
  fallback,
  disabled,
  onChange,
  onClear,
  clearLabel,
}: {
  label: string;
  value: string;
  hint?: string;
  placeholder?: string;
  /** The colour the swatch shows while the field is empty, so an unset override previews what is really used. */
  fallback?: string;
  disabled: boolean;
  onChange: (value: string) => void;
  onClear?: () => void;
  clearLabel?: string;
}) {
  const valid = hexPattern.test(value.trim());
  const empty = !value.trim();
  const swatch = valid ? normalizeHex(value) : empty && fallback && hexPattern.test(fallback.trim()) ? normalizeHex(fallback) : "#000000";
  return (
    <label className="field wl-color-field">
      <span>{label}</span>
      <div className={`wl-color-input ${!valid && !empty ? "wl-color-input--invalid" : ""}`}>
        <input type="color" value={swatch} onChange={(event) => onChange(event.target.value)} disabled={disabled} aria-label={label} />
        <input value={value} placeholder={placeholder} maxLength={7} spellCheck={false} onChange={(event) => onChange(event.target.value)} disabled={disabled} />
        {onClear && !empty ? <button type="button" className="wl-color-input__clear" onClick={onClear} disabled={disabled}>{clearLabel}</button> : null}
      </div>
      {hint ? <small>{hint}</small> : null}
    </label>
  );
}
