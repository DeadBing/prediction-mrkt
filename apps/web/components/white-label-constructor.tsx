"use client";

import { safeAssetUrl } from "../../shared/asset-url";
import Link from "next/link";
import { useEffect, useMemo, useRef, useState, type ChangeEvent } from "react";
import { Check, ExternalLink, ImageUp, Loader2, Palette, RotateCcw } from "lucide-react";
import {
  BrowserApiError,
  saveWhiteLabelDraft,
  uploadWhiteLabelDraftMedia,
  updateWhiteLabelDraft,
  type WhiteLabelDraftPayload,
  type WhiteLabelDraftResponse,
} from "@/lib/browser-api";
import {
  brandFieldErrors,
  brandInitials,
  contrastingInk,
  defaultConstructorColors,
  defaultConstructorExtraTokens,
  headerBackgroundToken,
  lightConstructorColors,
  lightConstructorExtraTokens,
  modeForColors,
  normalizeHexColor,
  paletteFromConstructor,
  paletteStyle,
  type BrandFields,
  type ConstructorColors,
  type ConstructorExtraTokens,
  type ConstructorToken,
} from "@/lib/white-label";
import { useI18n } from "./i18n-provider";

const MAXIMUM_SCHEME_NAME = 120;
const MAXIMUM_MEDIA_BYTES = 5 * 1024 * 1024;
const allowedBrandMediaTypes = new Set(["image/jpeg", "image/png", "image/webp", "image/gif"]);
type BrandMediaAsset = "logo" | "favicon";
type BrandMediaFiles = Record<BrandMediaAsset, File | null>;
type BrandMediaPreviews = Record<BrandMediaAsset, string | null>;

export function WhiteLabelConstructor() {
  const { t, locale } = useI18n();
  const [colors, setColors] = useState<ConstructorColors>(defaultConstructorColors);
  const [extraTokens, setExtraTokens] = useState<ConstructorExtraTokens>(defaultConstructorExtraTokens);
  const [fields, setFields] = useState<BrandFields>({ name: "", logoUrl: "", faviconUrl: "", supportEmail: "" });
  const [mediaFiles, setMediaFiles] = useState<BrandMediaFiles>({ logo: null, favicon: null });
  const [mediaPreviews, setMediaPreviews] = useState<BrandMediaPreviews>({ logo: null, favicon: null });
  const [mediaErrors, setMediaErrors] = useState<Partial<Record<BrandMediaAsset, string>>>({});
  const mediaObjectUrls = useRef<BrandMediaPreviews>({ logo: null, favicon: null });
  const [saved, setSaved] = useState<WhiteLabelDraftResponse | null>(null);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [needsLogin, setNeedsLogin] = useState(false);
  // A pristine form must not accuse anyone of leaving the name empty; errors surface once a field was touched or
  // a save was attempted.
  const [touched, setTouched] = useState<Partial<Record<keyof BrandFields, true>>>({});
  const [attempted, setAttempted] = useState(false);

  const palette = useMemo(() => paletteFromConstructor(colors), [colors]);
  const mode = modeForColors(colors);
  const errors = brandFieldErrors(fields);
  const brandName = fields.name.trim() || t("Ваш бренд", "Your brand");
  const logoPreviewUrl = mediaPreviews.logo ?? safeAssetUrl(fields.logoUrl);

  useEffect(() => () => {
    for (const objectUrl of Object.values(mediaObjectUrls.current)) {
      if (objectUrl) URL.revokeObjectURL(objectUrl);
    }
  }, []);

  const tokenLabels: Record<ConstructorToken, string> = {
    background: t("Фон страницы", "Page background"),
    surface: t("Фон карточек", "Card background"),
    accent: t("Кнопки", "Buttons"),
    accentContrast: t("Текст на кнопке", "Button text"),
    textPrimary: t("Основной текст", "Body text"),
    border: t("Границы", "Borders"),
  };

  const colorSections: Array<{ title: string; description: string; tokens: ConstructorToken[] }> = [
    {
      title: t("Основная область", "Main area"),
      description: t("Фон и основной текст страницы.", "Page background and body text."),
      tokens: ["background", "textPrimary"],
    },
    {
      title: t("Карточки", "Cards"),
      description: t("Поверхность карточек и их границы.", "Card surface and borders."),
      tokens: ["surface", "border"],
    },
    {
      title: t("Кнопки", "Buttons"),
      description: t("Акцентный цвет и текст на кнопке.", "Accent colour and button text."),
      tokens: ["accent", "accentContrast"],
    },
  ];

  const fieldErrorText: Record<"required" | "tooLong" | "invalid", string> = {
    required: t("Укажите название бренда.", "Enter a brand name."),
    tooLong: t("Слишком длинное значение.", "This value is too long."),
    invalid: t("Проверьте формат.", "Check the format."),
  };

  function fieldError(key: keyof BrandFields) {
    const problem = errors[key];
    if (!problem || (!attempted && !touched[key])) return null;
    return <em className="wl-field__error">{fieldErrorText[problem]}</em>;
  }

  function editField(key: keyof BrandFields, value: string) {
    setFields((current) => ({ ...current, [key]: value }));
    setTouched((current) => ({ ...current, [key]: true }));
  }

  function replaceMediaPreview(asset: BrandMediaAsset, nextUrl: string | null) {
    const previous = mediaObjectUrls.current[asset];
    if (previous) URL.revokeObjectURL(previous);
    mediaObjectUrls.current[asset] = nextUrl;
    setMediaPreviews((current) => ({ ...current, [asset]: nextUrl }));
  }

  function selectMedia(asset: BrandMediaAsset, event: ChangeEvent<HTMLInputElement>) {
    const file = event.target.files?.[0];
    // Let someone select the same file again after correcting an upload error.
    event.target.value = "";
    if (!file) return;

    const assetName = asset === "logo" ? t("логотип", "logo") : t("favicon", "favicon");
    if (!allowedBrandMediaTypes.has(file.type)) {
      setMediaErrors((current) => ({ ...current, [asset]: t(`Выберите для ${assetName} изображение JPEG, PNG, WebP или GIF.`, `Choose a JPEG, PNG, WebP, or GIF image for the ${assetName}.`) }));
      return;
    }
    if (file.size === 0 || file.size > MAXIMUM_MEDIA_BYTES) {
      setMediaErrors((current) => ({ ...current, [asset]: t(`Файл ${assetName} должен быть не больше 5 МБ и не пустым.`, `The ${assetName} file must be non-empty and no larger than 5 MiB.`) }));
      return;
    }

    replaceMediaPreview(asset, URL.createObjectURL(file));
    setMediaFiles((current) => ({ ...current, [asset]: file }));
    setMediaErrors((current) => ({ ...current, [asset]: undefined }));
  }

  function setColor(token: ConstructorToken, value: string) {
    setColors((current) => ({ ...current, [token]: value }));
    // A saved draft stays linked, so the next save replaces it rather than creating a near-identical brand.
  }

  function commitHex(token: ConstructorToken, value: string) {
    const normalized = normalizeHexColor(value);
    if (normalized) setColor(token, normalized);
  }

  function applyPreset(preset: ConstructorColors, presetExtraTokens: ConstructorExtraTokens) {
    setColors(preset);
    setExtraTokens(presetExtraTokens);
  }

  function useReadableButtonText() {
    setColor("accentContrast", contrastingInk(colors.accent));
  }

  function draftPayload(brandFields: BrandFields): WhiteLabelDraftPayload {
    const trimmedName = brandFields.name.trim();
    return {
      name: trimmedName,
      defaultLocale: locale,
      logoUrl: brandFields.logoUrl.trim() || null,
      faviconUrl: brandFields.faviconUrl.trim() || null,
      supportEmail: brandFields.supportEmail.trim() || null,
      colorSchemes: [{
        mode,
        name: `${trimmedName} ${mode === "Light" ? "light" : "dark"}`.slice(0, MAXIMUM_SCHEME_NAME),
        palette,
        extraTokens,
      }],
    };
  }

  async function uploadSelectedMedia(draftId: string): Promise<Partial<BrandFields>> {
    const uploads = await Promise.all((Object.entries(mediaFiles) as Array<[BrandMediaAsset, File | null]>).map(async ([asset, file]) => {
      if (!file) return null;
      const response = await uploadWhiteLabelDraftMedia(draftId, asset, file);
      return [asset, response.mediaUrl] as const;
    }));
    const uploaded: Partial<BrandFields> = {};
    for (const item of uploads) {
      if (!item) continue;
      uploaded[item[0] === "logo" ? "logoUrl" : "faviconUrl"] = item[1];
    }
    return uploaded;
  }

  async function save() {
    setAttempted(true);
    if (Object.keys(errors).length > 0) {
      setError(t("Проверьте поля бренда.", "Check the brand fields."));
      return;
    }

    setSaving(true);
    setError(null);
    setNeedsLogin(false);
    try {
      let response = saved
        ? await updateWhiteLabelDraft(saved.id, draftPayload(fields))
        : await saveWhiteLabelDraft(draftPayload(fields));
      setSaved(response);

      const uploaded = await uploadSelectedMedia(response.id);
      if (Object.keys(uploaded).length > 0) {
        const updatedFields = { ...fields, ...uploaded };
        response = await updateWhiteLabelDraft(response.id, draftPayload(updatedFields));
        setFields(updatedFields);
        setMediaFiles({ logo: null, favicon: null });
        replaceMediaPreview("logo", null);
        replaceMediaPreview("favicon", null);
        setSaved(response);
      }
    } catch (failure) {
      if (failure instanceof BrowserApiError && (failure.status === 401 || failure.status === 403)) {
        setNeedsLogin(true);
      } else if (failure instanceof BrowserApiError && failure.status === 404 && saved) {
        // The linked draft is gone or no longer editable. Fall back to creating a new one on the next click.
        setSaved(null);
        setError(t("Черновик больше недоступен для изменения. Нажмите «Сохранить» ещё раз, чтобы создать новый.",
          "That draft can no longer be edited. Press Save again to create a new one."));
      } else {
        setError(failure instanceof Error ? failure.message : t("Не удалось сохранить бренд.", "Could not save the brand."));
      }
    } finally {
      setSaving(false);
    }
  }

  return (
    <div className="shell wl-constructor">
      <header className="wl-constructor__intro">
        <span className="section-kicker"><Palette size={15} aria-hidden="true" /> {t("Конструктор бренда", "Brand constructor")}</span>
        <h1>{t("Соберите свой white label", "Build your white label")}</h1>
        <p>
          {t("Выберите цвета кнопок и фона, заполните данные бренда и посмотрите, как изменится сайт. Всё меняется сразу — сохранять нужно только готовый вариант.",
            "Choose button and background colours, fill in your brand details, and watch the site change. Everything updates instantly — save only when you are happy with it.")}
        </p>
      </header>

      <div className="wl-constructor__layout">
        <form className="wl-constructor__form" onSubmit={(event) => { event.preventDefault(); void save(); }}>
          <section className="wl-panel">
            <h2>{t("Данные бренда", "Brand details")}</h2>
            <label className="wl-field">
              <span>{t("Название", "Name")}</span>
              <input
                type="text"
                value={fields.name}
                maxLength={120}
                required
                placeholder={t("Например, Solaris Markets", "For example, Solaris Markets")}
                onChange={(event) => editField("name", event.target.value)}
              />
              {fieldError("name")}
            </label>
            <div className="wl-file-field">
              <span>{t("Логотип", "Logo")}</span>
              <label className="wl-file-field__picker">
                <ImageUp size={15} aria-hidden="true" />
                <span>{mediaFiles.logo ? mediaFiles.logo.name : t("Выбрать файл", "Choose file")}</span>
                <input type="file" accept="image/jpeg,image/png,image/webp,image/gif" onChange={(event) => selectMedia("logo", event)} />
              </label>
              <small>{t("JPEG, PNG, WebP или GIF · до 5 МБ", "JPEG, PNG, WebP, or GIF · up to 5 MiB")}</small>
              {mediaErrors.logo ? <em className="wl-field__error">{mediaErrors.logo}</em> : null}
            </div>
            <div className="wl-file-field">
              <span>{t("Favicon", "Favicon")}</span>
              <label className="wl-file-field__picker">
                <ImageUp size={15} aria-hidden="true" />
                <span>{mediaFiles.favicon ? mediaFiles.favicon.name : t("Выбрать файл", "Choose file")}</span>
                <input type="file" accept="image/jpeg,image/png,image/webp,image/gif" onChange={(event) => selectMedia("favicon", event)} />
              </label>
              <small>{t("JPEG, PNG, WebP или GIF · до 5 МБ", "JPEG, PNG, WebP, or GIF · up to 5 MiB")}</small>
              {mediaErrors.favicon ? <em className="wl-field__error">{mediaErrors.favicon}</em> : null}
            </div>
            <label className="wl-field">
              <span>{t("Почта поддержки", "Support email")}</span>
              <input
                type="email"
                value={fields.supportEmail}
                placeholder="support@example.com"
                onChange={(event) => editField("supportEmail", event.target.value)}
              />
              {fieldError("supportEmail")}
            </label>
          </section>

          <section className="wl-panel">
            <div className="wl-panel__heading">
              <h2>{t("Цвета", "Colours")}</h2>
              <div className="wl-preset-row">
                <button type="button" onClick={() => applyPreset(defaultConstructorColors, defaultConstructorExtraTokens)}>{t("Тёмная основа", "Dark base")}</button>
                <button type="button" onClick={() => applyPreset(lightConstructorColors, lightConstructorExtraTokens)}>{t("Светлая основа", "Light base")}</button>
              </div>
            </div>
            <div className="wl-color-section">
              <div className="wl-color-section__heading">
                <h3>{t("Шапка", "Header")}</h3>
                <p>{t("Отдельный фон верхней панели сайта.", "A separate background for the top site bar.")}</p>
              </div>
              <div className="wl-color">
                <label htmlFor="wl-color-header-background">{t("Фон шапки", "Header background")}</label>
                <div className="wl-color__inputs">
                  <input
                    id="wl-color-header-background"
                    type="color"
                    value={extraTokens[headerBackgroundToken]}
                    aria-label={t("Фон шапки", "Header background")}
                    onChange={(event) => setExtraTokens({ [headerBackgroundToken]: event.target.value })}
                  />
                  <input
                    type="text"
                    className="wl-color__hex"
                    value={extraTokens[headerBackgroundToken]}
                    spellCheck={false}
                    maxLength={7}
                    aria-label={`${t("Фон шапки", "Header background")} — HEX`}
                    onChange={(event) => setExtraTokens({ [headerBackgroundToken]: event.target.value })}
                    onBlur={(event) => {
                      const normalized = normalizeHexColor(event.target.value);
                      if (normalized) setExtraTokens({ [headerBackgroundToken]: normalized });
                    }}
                  />
                </div>
              </div>
            </div>
            {colorSections.map((section) => (
              <div className="wl-color-section" key={section.title}>
                <div className="wl-color-section__heading">
                  <h3>{section.title}</h3>
                  <p>{section.description}</p>
                </div>
                {section.tokens.map((token) => (
                  <div className="wl-color" key={token}>
                    <label htmlFor={`wl-color-${token}`}>{tokenLabels[token]}</label>
                    <div className="wl-color__inputs">
                      <input
                        id={`wl-color-${token}`}
                        type="color"
                        value={colors[token]}
                        aria-label={tokenLabels[token]}
                        onChange={(event) => setColor(token, event.target.value)}
                      />
                      <input
                        type="text"
                        className="wl-color__hex"
                        value={colors[token]}
                        spellCheck={false}
                        maxLength={7}
                        aria-label={`${tokenLabels[token]} — HEX`}
                        onChange={(event) => setColors((current) => ({ ...current, [token]: event.target.value }))}
                        onBlur={(event) => commitHex(token, event.target.value)}
                      />
                    </div>
                  </div>
                ))}
              </div>
            ))}
            <div className="wl-color__hint">
              <button type="button" className="wl-link-button" onClick={useReadableButtonText}>
                <RotateCcw size={14} aria-hidden="true" />
                {t("Подобрать читаемый текст кнопки", "Pick readable button text")}
              </button>
              <small>
                {t("Тема сохранится как", "The palette will be stored as")}{" "}
                <strong>{mode === "Light" ? t("светлая", "light") : t("тёмная", "dark")}</strong>
                {t(" — по яркости фона.", " — based on the background brightness.")}
              </small>
            </div>
          </section>

          <div className="wl-actions">
            <button type="submit" className="wl-save" disabled={saving}>
              {saving ? <Loader2 size={16} className="wl-spin" aria-hidden="true" /> : <Check size={16} aria-hidden="true" />}
              {saved ? t("Обновить бренд", "Update brand") : t("Сохранить бренд", "Save brand")}
            </button>
            {needsLogin ? (
              <p className="wl-actions__note" role="alert">
                {t("Чтобы сохранить бренд, войдите в аккаунт.", "Sign in to save your brand.")}{" "}
                <Link href="/login">{t("Войти", "Sign in")}</Link>
              </p>
            ) : null}
            {error ? <p className="wl-actions__note wl-actions__note--error" role="alert">{error}</p> : null}
            {saved ? (
              <p className="wl-actions__note wl-actions__note--ok">
                {t("Бренд сохранён как черновик", "Brand saved as a draft")} · <code>{saved.slug}</code>
                <Link className="wl-preview-link" href={saved.previewPath}>
                  {t("Открыть страницу бренда", "Open the brand page")} <ExternalLink size={13} aria-hidden="true" />
                </Link>
              </p>
            ) : null}
          </div>
        </form>

        <div className="wl-constructor__preview" aria-label={t("Предпросмотр сайта", "Site preview")}>
          <div className="wl-preview-frame" style={paletteStyle(palette, extraTokens)} data-mode={mode.toLowerCase()}>
            <div className="wl-preview-header">
              <span className="wl-preview-logo">
                {logoPreviewUrl
                  // eslint-disable-next-line @next/next/no-img-element -- the selected local file and API media URL cannot be pre-declared for next/image
                  ? <img src={logoPreviewUrl} alt="" width={28} height={28} />
                  : <i>{brandInitials(brandName)}</i>}
                <strong>{brandName}</strong>
              </span>
              <nav aria-hidden="true">
                <span>{t("Рынки", "Markets")}</span>
                <span>{t("Рейтинг", "Leaderboard")}</span>
              </nav>
              <button type="button" className="wl-preview-cta" aria-hidden="true">{t("Войти", "Sign in")}</button>
            </div>

            <div className="wl-preview-hero">
              <h3>{t("Прогнозы на часовые рынки", "Hourly prediction markets")}</h3>
              <p>{t("Открытая книга заявок и виртуальный баланс без денежной стоимости.", "An open order book and a virtual balance with no cash value.")}</p>
              <div className="wl-preview-buttons">
                <button type="button" className="wl-preview-cta" aria-hidden="true">{t("Начать", "Get started")}</button>
                <button type="button" className="wl-preview-ghost" aria-hidden="true">{t("Как это работает", "How it works")}</button>
              </div>
            </div>

            <div className="wl-preview-cards">
              {[
                { title: t("BTC/USDT выше цены открытия часа?", "Will BTC/USDT close above the hourly open?"), chance: 62 },
                { title: t("EUR/USD выше 1,09 к закрытию дня?", "Will EUR/USD close above 1.09 today?"), chance: 41 },
              ].map((card) => (
                <article className="wl-preview-card" key={card.title}>
                  <span className="wl-preview-card__eyebrow">{t("Крипто · Binance Spot", "Crypto · Binance Spot")}</span>
                  <h4>{card.title}</h4>
                  <div className="wl-preview-chance">
                    <div className="wl-preview-track"><i style={{ width: `${card.chance}%` }} /></div>
                    <strong>{card.chance}%</strong>
                  </div>
                  <div className="wl-preview-buttons wl-preview-buttons--compact">
                    <button type="button" className="wl-preview-cta" aria-hidden="true">{t("Да", "Yes")}</button>
                    <button type="button" className="wl-preview-ghost" aria-hidden="true">{t("Нет", "No")}</button>
                  </div>
                </article>
              ))}
            </div>

            <div className="wl-preview-footer">
              <span>© {brandName}</span>
              {fields.supportEmail.trim() ? <span>{fields.supportEmail.trim()}</span> : null}
            </div>
          </div>
          <small className="wl-preview-caption">
            {t("Предпросмотр использует те же цветовые переменные, что и настоящий сайт.",
              "The preview uses the same colour variables as the real site.")}
          </small>
        </div>
      </div>
    </div>
  );
}
