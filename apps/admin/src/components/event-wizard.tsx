"use client";

import Link from "next/link";
import Image from "next/image";
import { useEffect, useMemo, useRef, useState } from "react";
import { AdminClientApiError, changeMarketLifecycle, createEvent, createMarket, getCategories, uploadEventImage } from "@/lib/admin-client-api";
import type { CategoryOption } from "@/lib/admin-types";
import { Icon } from "./icon";
import { Badge } from "./ui";

interface OutcomeDraft {
  id: number;
  title: string;
  probability: number;
}

interface MarketDraft {
  id: number;
  title: string;
  outcomes: OutcomeDraft[];
}

const steps = [
  { label: "Событие", hint: "Контекст и категория" },
  { label: "Рынки", hint: "Вопросы и исходы" },
  { label: "Правила", hint: "Сроки и источники" },
  { label: "Проверка", hint: "Фиксация условий" },
];

const mockCategories: CategoryOption[] = [
  { id: "mock-economy", slug: "economy", title: "Экономика" },
  { id: "mock-politics", slug: "politics", title: "Политика" },
  { id: "mock-crypto", slug: "crypto", title: "Крипто" },
  { id: "mock-sport", slug: "sport", title: "Спорт" },
  { id: "mock-science", slug: "science", title: "Наука" },
];

type PublishState =
  | { status: "idle" }
  | { status: "pending"; message: string }
  | { status: "success"; eventId: string; marketsCreated: number; marketIds: string[] }
  | { status: "error"; message: string };

type ImageState =
  | { status: "idle" }
  | { status: "pending" }
  | { status: "success" }
  | { status: "skipped" }
  | { status: "error"; message: string };

const waitForMock = () => new Promise((resolve) => window.setTimeout(resolve, 450));
const allowedImageTypes = new Set(["image/jpeg", "image/png", "image/webp"]);
const maxImageBytes = 5 * 1024 * 1024;
const isHttpUrl = (value: string) => {
  try {
    return ["http:", "https:"].includes(new URL(value).protocol);
  } catch {
    return false;
  }
};
const makeOutcomes = (count: number): OutcomeDraft[] => {
  const totalBps = 10_000;
  const base = Math.floor(totalBps / count);
  const remainder = totalBps % count;
  return Array.from({ length: count }, (_, index) => ({
    id: Date.now() + index + Math.floor(Math.random() * 1_000),
    title: count === 2 ? (index === 0 ? "Да" : "Нет") : `Исход ${index + 1}`,
    probability: (base + (index < remainder ? 1 : 0)) / 100,
  }));
};

export function EventWizard({ mockMode }: { mockMode: boolean }) {
  const [step, setStep] = useState(0);
  const [title, setTitle] = useState("Решение ЕЦБ · сентябрь 2026");
  const [description, setDescription] = useState("Решение по ставке и комментарии ЕЦБ по итогам заседания в сентябре 2026 года.");
  const [slug, setSlug] = useState("ecb-september-2026");
  const [opensAt, setOpensAt] = useState("2026-08-18T09:00");
  const [closesAt, setClosesAt] = useState("2026-09-17T12:30");
  const [rules, setRules] = useState("Рынок рассчитывается как ДА, если в официальном пресс-релизе ЕЦБ по итогам заседания 17 сентября 2026 года депозитная ставка будет снижена не менее чем на 0,25 процентного пункта относительно значения до заседания. Во всех иных случаях — НЕТ.");
  const [sourceName, setSourceName] = useState("European Central Bank");
  const [sourceUrl, setSourceUrl] = useState("https://www.ecb.europa.eu/press/pr/date/2026/");
  const [publishReason, setPublishReason] = useState("");
  const [categories, setCategories] = useState<CategoryOption[]>(mockMode ? mockCategories : []);
  const [categoryId, setCategoryId] = useState(mockMode ? mockCategories[0].id : "");
  const [categoryError, setCategoryError] = useState<string | null>(null);
  const [publish, setPublish] = useState<PublishState>({ status: "idle" });
  const [imageFile, setImageFile] = useState<File | null>(null);
  const [imagePreviewUrl, setImagePreviewUrl] = useState<string | null>(null);
  const [imageState, setImageState] = useState<ImageState>({ status: "idle" });
  const [createdEventId, setCreatedEventId] = useState<string | null>(null);
  const [imageStageComplete, setImageStageComplete] = useState(false);
  const [marketsCreatedCheckpoint, setMarketsCreatedCheckpoint] = useState(0);
  const [createdMarketIds, setCreatedMarketIds] = useState<string[]>([]);
  const imageInputRef = useRef<HTMLInputElement>(null);
  const [markets, setMarkets] = useState<MarketDraft[]>([
    { id: 1, title: "Снизит ли ЕЦБ депозитную ставку минимум на 25 б.п.?", outcomes: [{ id: 11, title: "Да", probability: 58 }, { id: 12, title: "Нет", probability: 42 }] },
    { id: 2, title: "Каким будет решение ЕЦБ?", outcomes: [{ id: 21, title: "Снижение", probability: 39 }, { id: 22, title: "Без изменений", probability: 51 }, { id: 23, title: "Повышение", probability: 10 }] },
  ]);

  const completed = useMemo(() => Math.round((step / (steps.length - 1)) * 100), [step]);
  const category = categories.find((item) => item.id === categoryId)?.title ?? "Без категории";
  const marketStructureValid = markets.length > 0 && markets.every((market) => market.title.trim() && market.outcomes.length >= 2 && market.outcomes.length <= 10 &&
    market.outcomes.every((outcome) => outcome.title.trim() && outcome.probability > 0 && outcome.probability < 100) &&
    market.outcomes.reduce((sum, outcome) => sum + Math.round(outcome.probability * 100), 0) === 10_000);
  const scheduleValid = Number.isFinite(new Date(opensAt).getTime()) && Number.isFinite(new Date(closesAt).getTime()) &&
    new Date(opensAt).getTime() < new Date(closesAt).getTime();
  const sourceValid = Boolean(sourceName.trim()) && isHttpUrl(sourceUrl.trim());
  const reviewChecks = [
    { label: "Событие и категория заполнены", passed: Boolean(title.trim() && slug.trim() && categoryId), hint: "Проверка обязательных полей" },
    { label: "Вопросы, исходы и вероятности валидны", passed: marketStructureValid, hint: "2–10 исходов, сумма 100%" },
    { label: "Правила и HTTP(S)-источник указаны", passed: Boolean(rules.trim()) && sourceValid, hint: "Будут сохранены в rules snapshot" },
    { label: "Торговое окно упорядочено", passed: scheduleValid, hint: "Закрытие позже открытия; future-check выполняется при отправке" },
    { label: "Причина публикации указана", passed: publishReason.trim().length >= 5, hint: "Сохранится в audit для каждого рынка" },
    { label: "Provisioning полного набора", passed: false, hint: "Выполнится атомарно перед schedule/open" },
  ];
  const readiness = Math.round(reviewChecks.filter((check) => check.passed).length / reviewChecks.length * 100);

  useEffect(() => {
    if (mockMode) return;
    let cancelled = false;
    getCategories()
      .then((items) => {
        if (cancelled) return;
        setCategories(items);
        setCategoryId((current) => current || items[0]?.id || "");
      })
      .catch((error) => {
        if (!cancelled) setCategoryError(error instanceof AdminClientApiError ? error.message : "Не удалось загрузить категории");
      });
    return () => { cancelled = true; };
  }, [mockMode]);

  useEffect(() => () => {
    if (imagePreviewUrl) URL.revokeObjectURL(imagePreviewUrl);
  }, [imagePreviewUrl]);

  const selectImage = (file: File | null) => {
    if (!file) {
      setImageFile(null);
      setImagePreviewUrl(null);
      setImageState({ status: "idle" });
      return;
    }
    if (!allowedImageTypes.has(file.type)) {
      setImageFile(null);
      setImagePreviewUrl(null);
      setImageState({ status: "error", message: "Поддерживаются только JPEG, PNG и WebP." });
      if (imageInputRef.current) imageInputRef.current.value = "";
      return;
    }
    if (file.size > maxImageBytes) {
      setImageFile(null);
      setImagePreviewUrl(null);
      setImageState({ status: "error", message: "Файл больше 5 МиБ. Выберите изображение меньшего размера." });
      if (imageInputRef.current) imageInputRef.current.value = "";
      return;
    }
    setImageFile(file);
    setImagePreviewUrl(URL.createObjectURL(file));
    setImageState({ status: "idle" });
  };

  const removeImage = () => {
    selectImage(null);
    if (imageInputRef.current) imageInputRef.current.value = "";
  };

  const addMarket = () => {
    setMarkets((current) => [...current, { id: Date.now(), title: "Новый рынок", outcomes: makeOutcomes(2) }]);
  };

  const updateMarketOutcomes = (marketId: number, updater: (outcomes: OutcomeDraft[]) => OutcomeDraft[]) => {
    setMarkets((current) => current.map((market) => market.id === marketId ? { ...market, outcomes: updater(market.outcomes) } : market));
  };

  const addOutcome = (marketId: number) => updateMarketOutcomes(marketId, (outcomes) => {
    if (outcomes.length >= 10) return outcomes;
    const next = makeOutcomes(outcomes.length + 1);
    return next.map((item, index) => ({ ...item, title: outcomes[index]?.title ?? item.title }));
  });

  const removeOutcome = (marketId: number, outcomeId: number) => updateMarketOutcomes(marketId, (outcomes) => {
    if (outcomes.length <= 2) return outcomes;
    const remaining = outcomes.filter((outcome) => outcome.id !== outcomeId);
    const normalized = makeOutcomes(remaining.length);
    return normalized.map((item, index) => ({ ...item, title: remaining[index]?.title ?? item.title }));
  });

  const publishEvent = async () => {
    if (!title.trim() || !slug.trim() || !categoryId || !rules.trim() || !markets.length) {
      setPublish({ status: "error", message: "Заполните название, slug, категорию, правила и добавьте хотя бы один рынок." });
      return;
    }
    const invalidMarket = markets.find((market) => !market.title.trim() || market.outcomes.length < 2 || market.outcomes.length > 10 ||
      market.outcomes.some((outcome) => !outcome.title.trim() || outcome.probability <= 0 || outcome.probability >= 100) ||
      Math.abs(market.outcomes.reduce((sum, outcome) => sum + Math.round(outcome.probability * 100), 0) - 10_000) > 0);
    if (invalidMarket) {
      setPublish({ status: "error", message: `В рынке «${invalidMarket.title || "без названия"}» должно быть 2–10 исходов, а вероятности должны точно давать 100%.` });
      return;
    }
    if (!sourceValid) {
      setPublish({ status: "error", message: "Укажите название и корректный HTTP(S) URL первичного источника." });
      return;
    }
    if (imageState.status === "error" && !imageFile) {
      setPublish({ status: "error", message: "Исправьте файл обложки либо пропустите загрузку." });
      return;
    }
    if (publishReason.trim().length < 5) {
      setPublish({ status: "error", message: "Укажите содержательную причину публикации для системного аудита." });
      return;
    }

    let eventId = createdEventId ?? "";
    let marketsCreated = marketsCreatedCheckpoint;
    const marketIds = [...createdMarketIds];
    try {
      const opensAtIso = new Date(opensAt).toISOString();
      const closesAtIso = new Date(closesAt).toISOString();
      if (new Date(opensAtIso) >= new Date(closesAtIso)) throw new Error("Время закрытия должно быть позже открытия.");
      if (new Date(closesAtIso).getTime() <= Date.now()) throw new Error("Время закрытия должно быть в будущем.");

      if (mockMode) {
        setPublish({ status: "pending", message: imageFile ? "Готовим локальный preview обложки…" : "Создаём mock-событие…" });
        if (imageFile) setImageState({ status: "pending" });
        await waitForMock();
        setImageState({ status: imageFile ? "success" : "skipped" });
        setImageStageComplete(true);
        setPublish({ status: "success", eventId: `mock-${slug}`, marketsCreated: markets.length, marketIds: markets.map((_, index) => `mock-market-${index + 1}`) });
        return;
      }

      if (!eventId) {
        setPublish({ status: "pending", message: "Создаём событие…" });
        const createdEvent = await createEvent({
          categoryId,
          slug: slug.trim(),
          title: title.trim(),
          description: description.trim() || null,
          imageUrl: null,
          startsAt: opensAtIso,
        });
        eventId = createdEvent.id;
        if (!eventId) throw new Error("API не вернул ID созданного события");
        setCreatedEventId(eventId);
      }

      if (!imageStageComplete) {
        if (imageFile) {
          setPublish({ status: "pending", message: "Загружаем обложку события…" });
          setImageState({ status: "pending" });
          try {
            await uploadEventImage(eventId, imageFile);
            setImageStageComplete(true);
            setImageState({ status: "success" });
          } catch (error) {
            const message = error instanceof AdminClientApiError || error instanceof Error ? error.message : "Не удалось загрузить обложку";
            setImageState({ status: "error", message });
            throw error;
          }
        } else {
          setImageStageComplete(true);
          setImageState({ status: "skipped" });
        }
      }

      const rulesWithSource = `${rules.trim()}\n\nИсточник: ${sourceName.trim()}${sourceUrl.trim() ? ` (${sourceUrl.trim()})` : ""}`;
      for (const [index, market] of markets.entries()) {
        if (index < marketsCreated) continue;
        let marketId = marketIds[index];
        if (!marketId) {
          setPublish({ status: "pending", message: `Создаём рынок ${index + 1} из ${markets.length}…` });
          const created = await createMarket({
            eventId,
            slug: `${slug.trim()}-market-${index + 1}`,
            title: market.title.trim(),
            rules: rulesWithSource,
            template: market.outcomes.length === 2 ? "ManualBinary" : "MutuallyExclusive",
            opensAt: opensAtIso,
            closesAt: closesAtIso,
            outcomes: market.outcomes.map((outcome, outcomeIndex) => ({
              slug: `outcome-${outcomeIndex + 1}`,
              title: outcome.title.trim(),
              initialProbabilityBps: Math.round(outcome.probability * 100),
              sortOrder: outcomeIndex,
            })),
            sourceSymbol: null,
            sourceInterval: null,
          });
          marketId = created.id;
          if (!marketId) throw new Error("API не вернул ID созданного рынка");
          marketIds[index] = marketId;
          setCreatedMarketIds([...marketIds]);
        }
        const action = Date.now() >= new Date(opensAtIso).getTime() ? "open" : "schedule";
        setPublish({ status: "pending", message: `${action === "open" ? "Открываем" : "Планируем"} рынок ${index + 1} из ${markets.length}…` });
        await changeMarketLifecycle(marketId, action, { reason: publishReason.trim() });
        marketsCreated += 1;
        setMarketsCreatedCheckpoint(marketsCreated);
      }
      setPublish({ status: "success", eventId, marketsCreated, marketIds });
    } catch (error) {
      const detail = error instanceof AdminClientApiError || error instanceof Error ? error.message : "Неизвестная ошибка API";
      const partial = eventId ? ` Событие ${eventId} уже создано; рынков создано: ${marketsCreated}.` : "";
      setPublish({ status: "error", message: `${detail}${detail.endsWith(".") ? "" : "."}${partial}` });
    }
  };

  return (
    <div className="wizard-page">
      <header className="wizard-header">
        <div>
          <Link href="/events" className="back-link"><Icon name="arrow-left" width={15} height={15} /> События</Link>
          <h1>Новое событие</h1>
          <p>Условия зафиксируются после публикации первого рынка.</p>
        </div>
        <div className="wizard-header__status"><Badge tone={mockMode ? "info" : "neutral"}>{mockMode ? "Mock mode" : "Черновик"}</Badge><span>{mockMode ? "API отключён" : "Данные будут отправлены в API"}</span></div>
      </header>

      <div className="wizard-layout">
        <aside className="wizard-steps">
          <div className="wizard-progress"><span style={{ width: `${completed}%` }} /></div>
          {steps.map((item, index) => (
            <button type="button" className={`${index === step ? "wizard-step--active" : ""} ${index < step ? "wizard-step--done" : ""}`} onClick={() => setStep(index)} disabled={Boolean(createdEventId)} title={createdEventId ? "Событие уже создано; завершите upload и создание рынков" : undefined} key={item.label}>
              <span>{index < step ? <Icon name="check" width={15} height={15} /> : index + 1}</span>
              <span><strong>{item.label}</strong><small>{item.hint}</small></span>
            </button>
          ))}
          <div className="wizard-safety-note"><Icon name="lock" width={17} height={17} /><span><strong>Неизменяемые поля</strong><small>Правила, payout и время закрытия нельзя менять после публикации.</small></span></div>
        </aside>

        <section className="wizard-card">
          {step === 0 ? (
            <div className="form-section">
              <div className="form-section__heading"><span>01</span><div><h2>Контекст события</h2><p>Объедините связанные рынки в одну понятную историю.</p></div></div>
              <label className="field field--wide"><span>Название события</span><input value={title} maxLength={200} onChange={(event) => setTitle(event.target.value)} /><small>{title.length}/200</small></label>
              <div className="field-grid">
                <label className="field"><span>Категория</span><select value={categoryId} onChange={(event) => setCategoryId(event.target.value)} disabled={!categories.length}>{categories.length ? categories.map((item) => <option value={item.id} key={item.id}>{item.title}</option>) : <option>Загрузка…</option>}</select>{categoryError ? <small className="field-error">{categoryError}</small> : null}</label>
                <label className="field"><span>Подкатегория</span><select defaultValue="Центральные банки"><option>Центральные банки</option><option>Макроэкономика</option><option>Рынки капитала</option></select></label>
              </div>
              <label className="field field--wide"><span>Краткое описание</span><textarea rows={5} maxLength={2000} value={description} onChange={(event) => setDescription(event.target.value)} /><small>Покажем на странице события над списком рынков.</small></label>
              <div className="field-grid">
                <label className="field"><span>Slug</span><div className="input-prefix"><span>/event/</span><input value={slug} onChange={(event) => setSlug(event.target.value.toLowerCase().replace(/[^a-z0-9-]/g, "-"))} /></div></label>
                <label className="field"><span>Ответственный</span><select defaultValue="Анна Крылова"><option>Анна Крылова</option><option>Илья Романов</option><option>Мария Левина</option></select></label>
              </div>
            </div>
          ) : null}

          {step === 1 ? (
            <div className="form-section">
              <div className="form-section__heading"><span>02</span><div><h2>Рынки события</h2><p>Каждый рынок содержит от 2 до 10 взаимоисключающих исходов; payout полного набора — 1 VUSD.</p></div><button type="button" className="button button--secondary" onClick={addMarket}><Icon name="plus" width={16} height={16} /> Добавить рынок</button></div>
              <div className="market-builder-list">
                {markets.map((market, index) => (
                  <article className="market-builder" key={market.id}>
                    <div className="market-builder__top"><span className="drag-handle">⠿</span><strong>Рынок {index + 1}</strong><Badge tone="info">{market.outcomes.length} исхода</Badge><button type="button" aria-label="Удалить рынок" onClick={() => setMarkets((current) => current.filter((item) => item.id !== market.id))}><Icon name="x" width={16} height={16} /></button></div>
                    <label className="field field--wide"><span>Вопрос рынка</span><input value={market.title} maxLength={200} onChange={(event) => setMarkets((current) => current.map((item) => item.id === market.id ? { ...item, title: event.target.value } : item))} /></label>
                    <div className="market-builder__outcomes">
                      {market.outcomes.map((outcome, outcomeIndex) => (
                        <div className="market-outcome-editor" key={outcome.id}>
                          <span>{String(outcomeIndex + 1).padStart(2, "0")}</span>
                          <label><small>Название</small><input value={outcome.title} maxLength={120} onChange={(event) => updateMarketOutcomes(market.id, (outcomes) => outcomes.map((item) => item.id === outcome.id ? { ...item, title: event.target.value } : item))} /></label>
                          <label><small>Вероятность</small><div><input type="number" min="0.01" max="99.99" step="0.01" value={outcome.probability} onChange={(event) => updateMarketOutcomes(market.id, (outcomes) => outcomes.map((item) => item.id === outcome.id ? { ...item, probability: Number(event.target.value) } : item))} /><b>%</b></div></label>
                          <button type="button" aria-label={`Удалить исход ${outcome.title}`} disabled={market.outcomes.length <= 2} onClick={() => removeOutcome(market.id, outcome.id)}><Icon name="x" width={15} height={15} /></button>
                        </div>
                      ))}
                      <div className="market-outcome-summary">
                        <span>Сумма · <strong>{market.outcomes.reduce((sum, outcome) => sum + Number(outcome.probability || 0), 0).toFixed(2)}%</strong></span>
                        <button type="button" className="button button--secondary" disabled={market.outcomes.length >= 10} onClick={() => addOutcome(market.id)}><Icon name="plus" width={14} height={14} /> Исход</button>
                      </div>
                    </div>
                  </article>
                ))}
              </div>
            </div>
          ) : null}

          {step === 2 ? (
            <div className="form-section">
              <div className="form-section__heading"><span>03</span><div><h2>Правила и сроки</h2><p>Источник должен однозначно определить итог каждого рынка.</p></div></div>
              <div className="field-grid">
                <label className="field"><span>Открыть торги</span><input type="datetime-local" value={opensAt} onChange={(event) => setOpensAt(event.target.value)} /></label>
                <label className="field"><span>Закрыть торги</span><input type="datetime-local" value={closesAt} onChange={(event) => setClosesAt(event.target.value)} /></label>
              </div>
              <label className="field field--wide"><span>Правила определения исхода</span><textarea rows={7} maxLength={9000} value={rules} onChange={(event) => setRules(event.target.value)} /></label>
              <div className="field-grid">
                <label className="field"><span>Основной источник</span><input value={sourceName} maxLength={200} onChange={(event) => setSourceName(event.target.value)} /></label>
                <label className="field"><span>URL источника</span><input type="url" value={sourceUrl} maxLength={500} onChange={(event) => setSourceUrl(event.target.value)} /></label>
              </div>
              <div className="policy-box"><Icon name="shield" width={19} height={19} /><div><strong>Нейтральный расчёт</strong><p>Только для заранее предусмотренного неопределимого события 1 VUSD делится поровну между исходами. Временная недоступность Binance не запускает отмену.</p></div><Badge tone="warning">1 VUSD / N</Badge></div>
            </div>
          ) : null}

          {step === 3 ? (
            <div className="form-section review-section">
              <div className="form-section__heading"><span>04</span><div><h2>Проверка перед публикацией</h2><p>После публикации критические условия станут неизменяемыми.</p></div></div>
              <div className="review-hero"><div><span className="category-mark">{category.slice(0, 1).toUpperCase()}</span><div><Badge tone="info">{category}</Badge><h3>{title}</h3><p>{markets.length} рынка · {markets.reduce((sum, market) => sum + market.outcomes.length, 0)} исходов</p></div></div><span className="review-score"><strong>{readiness}</strong><small>готовность</small></span></div>
              <div className={`event-image-upload event-image-upload--${imageState.status}`}>
                <div className="event-image-upload__preview">{imagePreviewUrl ? <Image src={imagePreviewUrl} alt="Предпросмотр обложки события" width={240} height={120} unoptimized /> : <Icon name="archive" width={24} height={24} />}</div>
                <div className="event-image-upload__copy">
                  <div><strong>Обложка события</strong><Badge tone={imageState.status === "success" ? "positive" : imageState.status === "error" ? "danger" : imageState.status === "pending" ? "info" : "neutral"}>{imageState.status === "success" ? mockMode ? "Локальный preview" : "Загружено" : imageState.status === "pending" ? "Загрузка…" : imageState.status === "error" ? "Ошибка" : imageState.status === "skipped" ? "Пропущено" : "Опционально"}</Badge></div>
                  <small>JPEG, PNG или WebP · не более 5 МиБ. Без файла этап будет пропущен.</small>
                  {imageFile ? <em>{imageFile.name} · {(imageFile.size / 1024 / 1024).toLocaleString("ru-RU", { maximumFractionDigits: 2 })} МиБ</em> : null}
                  {imageState.status === "error" ? <span role="alert">{imageState.message}</span> : null}
                  {imageState.status === "success" && mockMode ? <span>Файл остаётся только в браузере и не отправляется в API.</span> : null}
                </div>
                <div className="event-image-upload__actions">
                  <input ref={imageInputRef} className="event-image-input" type="file" accept="image/jpeg,image/png,image/webp" onChange={(event) => selectImage(event.target.files?.[0] ?? null)} disabled={publish.status === "pending" || imageStageComplete || publish.status === "success"} aria-label="Выбрать обложку события" />
                  {(imageFile || imageState.status === "error") && !imageStageComplete && publish.status !== "pending" && publish.status !== "success" ? <button className="button button--ghost" type="button" onClick={removeImage}>Пропустить</button> : null}
                </div>
              </div>
              <div className="review-checks">
                {reviewChecks.map((check) => <div key={check.label}><span className={check.passed ? "check-ok" : "check-pending"}>{check.passed ? <Icon name="check" width={14} height={14} /> : "!"}</span><span><strong>{check.label}</strong><small>{check.hint}</small></span></div>)}
              </div>
              <label className="field field--wide"><span>Причина публикации</span><textarea rows={3} maxLength={500} value={publishReason} onChange={(event) => setPublishReason(event.target.value)} placeholder="Например: правила и первичный источник проверены редактором" /><small>Обязательно · одна причина будет записана для schedule/open каждого рынка.</small></label>
              <div className="publish-note"><Icon name="lock" width={18} height={18} /><p><strong>Публикация зафиксирует условия рынка.</strong> Действие попадёт в системный журнал, а правила получат версию 1.</p></div>
            </div>
          ) : null}

          <footer className="wizard-footer">
            <button type="button" className="button button--secondary" onClick={() => setStep((current) => Math.max(0, current - 1))} disabled={step === 0 || Boolean(createdEventId)}><Icon name="arrow-left" width={16} height={16} /> Назад</button>
            <span>Шаг {step + 1} из {steps.length}</span>
            {step < steps.length - 1 ? <button type="button" className="button button--primary" onClick={() => setStep((current) => Math.min(steps.length - 1, current + 1))}>Продолжить <Icon name="arrow-right" width={16} height={16} /></button> : <button type="button" className="button button--primary" onClick={() => void publishEvent()} disabled={publish.status === "pending" || publish.status === "success" || publishReason.trim().length < 5}>{publish.status === "pending" ? <span className="button-spinner" /> : <Icon name={createdEventId ? "arrow-right" : "lock"} width={16} height={16} />} {publish.status === "pending" ? "Публикуем…" : publish.status === "success" ? "Опубликовано" : createdEventId ? "Продолжить" : "Опубликовать"}</button>}
          </footer>
          {publish.status !== "idle" ? <div className={`action-feedback action-feedback--${publish.status}`} role="status"><Icon name={publish.status === "success" ? "check" : publish.status === "error" ? "flag" : "refresh"} width={16} height={16} /><span>{publish.status === "success" ? <>Событие <code>{publish.eventId}</code> и {publish.marketsCreated} рынка созданы. <Link href="/events">Каталог</Link>{!mockMode ? publish.marketIds.map((marketId, index) => <Link href={`/markets/${marketId}`} key={marketId}>Рынок {index + 1}</Link>) : null}</> : publish.message}</span></div> : null}
        </section>

        <aside className="wizard-preview">
          <span className="wizard-preview__label"><Icon name="eye" width={15} height={15} /> Предпросмотр</span>
          <div className={`preview-cover ${imagePreviewUrl ? "preview-cover--image" : ""}`}>{imagePreviewUrl ? <Image src={imagePreviewUrl} alt="" width={640} height={320} unoptimized /> : <><span>{category.slice(0, 1)}</span><i /><i /></>}</div>
          <Badge tone="info">{category}</Badge>
          <h3>{title || "Название события"}</h3>
          <p>Следите за вероятностями и торгуйте исходами заседания.</p>
          <div className="preview-market">
            <small>{markets[0]?.title ?? "Первый рынок"}</small>
            <div>{(markets[0]?.outcomes ?? makeOutcomes(2)).slice(0, 3).map((outcome) => <span key={outcome.id}>{outcome.title} <b>{(outcome.probability / 100).toFixed(2).replace(".", ",")} VUSD</b></span>)}</div>
          </div>
          <div className="preview-meta"><span><Icon name="layers" width={14} height={14} /> {markets.length} рынка</span><span><Icon name="calendar" width={14} height={14} /> 18 авг</span></div>
        </aside>
      </div>
    </div>
  );
}
