import type { Metadata } from "next";
import { Fragment } from "react";
import { Icon } from "@/components/icon";
import { LocalDateTime } from "@/components/local-date-time";
import { NaturalActivationTable } from "@/components/natural-activation-table";
import { NaturalStallIntervention } from "@/components/natural-stall-intervention";
import { Badge, PageHeader, Stat } from "@/components/ui";
import { getAdminI18n } from "@/i18n/server";
import { getAdminApi, isAdminMockMode } from "@/lib/admin-api";
import type { NaturalEarthquakeOccurrence, NaturalWeatherOccurrence } from "@/lib/admin-types";
import {
  formatCalendarDate,
  formatCelsius,
  formatMagnitude,
  formatNumber,
  formatProbabilityBps,
  translatedNaturalFallbackReason,
  translatedNaturalOccurrenceStatus,
  translatedNaturalProbabilitySource,
  translatedNaturalThresholdSource,
} from "@/lib/format";

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getAdminI18n();
  return { title: t("Природа") };
}

export const dynamic = "force-dynamic";

/** An occurrence needs an operator when it stalled or when the last automation attempt left an error behind. */
const needsAttention = (occurrence: { status: string; lastError: string | null }) =>
  occurrence.status === "Stalled" || Boolean(occurrence.lastError);

export default async function NaturalPage() {
  const { locale, t } = await getAdminI18n();
  const api = getAdminApi();
  const [earthquakes, weather, config] = await Promise.all([
    api.getNaturalEarthquakes(),
    api.getNaturalWeather(),
    api.getNaturalConfig(),
  ]);

  const countryNames = new Map(config.countries.map((country) =>
    [country.code, locale === "en" ? country.nameEn : country.nameRu]));
  const cityNames = new Map(config.cities.map((city) => [city.code, {
    city: locale === "en" ? city.cityNameEn : city.cityNameRu,
    country: locale === "en" ? city.countryNameEn : city.countryNameRu,
  }]));
  const activeCountries = config.countries.filter((country) => country.isActive).length;
  const activeCities = config.cities.filter((city) => city.isActive).length;
  const attention = earthquakes.occurrences.filter(needsAttention).length
    + weather.occurrences.filter(needsAttention).length
    + earthquakes.ingestion.filter((window) => Boolean(window.lastError)).length;
  const fallbacks = weather.occurrences.filter((occurrence) => occurrence.probabilitySource === "Fallback").length;

  // An active country legitimately has no window when its history yields no threshold of at least 1, so the month is
  // skipped instead of publishing a clamped question. That is an expected state and must not read as a failure.
  const now = new Date();
  const currentPeriodStartMs = Date.UTC(now.getUTCFullYear(), now.getUTCMonth(), 1);
  const countriesWithCurrentWindow = new Set(earthquakes.occurrences
    .filter((occurrence) => Date.parse(occurrence.periodStart) >= currentPeriodStartMs)
    .map((occurrence) => occurrence.countryCode));
  const countriesWithoutCurrentWindow = config.countries
    .filter((country) => country.isActive && !countriesWithCurrentWindow.has(country.code))
    .map((country) => locale === "en" ? country.nameEn : country.nameRu);
  const namedCountries = countriesWithoutCurrentWindow.slice(0, 8);
  const unnamedCountryCount = countriesWithoutCurrentWindow.length - namedCountries.length;
  const uncoveredCountryList = unnamedCountryCount > 0
    ? t("{countries} и ещё {rest}", { countries: namedCountries.join(", "), rest: formatNumber(unnamedCountryCount, locale) })
    : namedCountries.join(", ");

  const conditionMet = (at: string | null) => at
    ? <span className="natural-condition-met"><Icon name="zap" width={12} height={12} /> <LocalDateTime value={at} /></span>
    : <span className="muted-value">{t("нет")}</span>;
  const resultBadge = (result: boolean | null) => result === null
    ? <span className="muted-value">{t("нет")}</span>
    : <Badge tone={result ? "positive" : "neutral"}>{t(result ? "Да" : "Нет")}</Badge>;
  const retries = (occurrence: { attempts: number; nextAttemptAt: string | null }) => (
    <>
      <strong>{formatNumber(occurrence.attempts, locale)}</strong>
      {occurrence.nextAttemptAt ? <small className="muted-value"><LocalDateTime value={occurrence.nextAttemptAt} /></small> : null}
    </>
  );
  const lastError = (value: string | null) => value
    ? <span className="natural-error" title={value}>{value}</span>
    : <span className="muted-value">{t("нет")}</span>;

  const earthquakeRow = (occurrence: NaturalEarthquakeOccurrence) => {
    const status = translatedNaturalOccurrenceStatus(occurrence.status, t);
    return (
      <Fragment key={occurrence.id}>
      <tr>
        <td>
          <strong>{countryNames.get(occurrence.countryCode) ?? occurrence.countryCode}</strong>
          <small className="muted-value"> {occurrence.countryCode} · {occurrence.provider}</small>
        </td>
        <td>
          <LocalDateTime value={occurrence.periodStart} />
          <small className="muted-value"> → <LocalDateTime value={occurrence.periodEnd} /></small>
        </td>
        <td>
          <strong>{t("от {threshold}", { threshold: formatNumber(occurrence.calculatedMagnitude, locale) })}</strong>
          <small className="muted-value">{formatProbabilityBps(occurrence.magnitudeBaseProbabilityBps, locale)} · {translatedNaturalThresholdSource(occurrence.magnitudeThresholdSource, t)}</small>
        </td>
        <td>
          <strong>{t("от {threshold}", { threshold: formatNumber(occurrence.calculatedCount, locale) })}</strong>
          <small className="muted-value">{formatProbabilityBps(occurrence.countBaseProbabilityBps, locale)} · {translatedNaturalThresholdSource(occurrence.countThresholdSource, t)}</small>
        </td>
        <td>{t("магнитуда не ниже {value}", { value: formatMagnitude(occurrence.minimumMagnitude, locale) })}</td>
        <td>
          <div className="natural-stack">
            <span>{t("Магнитуда")} · {conditionMet(occurrence.magnitudeConditionMetAt)}</span>
            <span>{t("Количество событий")} · {conditionMet(occurrence.countConditionMetAt)}</span>
          </div>
        </td>
        <td>
          <div className="natural-stack">
            <span>{occurrence.observedMaximumMagnitude === null ? <span className="muted-value">{t("нет")}</span> : formatMagnitude(occurrence.observedMaximumMagnitude, locale)} · {resultBadge(occurrence.magnitudeResult)}</span>
            <span>{occurrence.observedCount === null ? <span className="muted-value">{t("нет")}</span> : formatNumber(occurrence.observedCount, locale)} · {resultBadge(occurrence.countResult)}</span>
          </div>
        </td>
        <td><Badge tone={status.tone} dot>{status.label}</Badge></td>
        <td>{retries(occurrence)}</td>
        <td>{lastError(occurrence.lastError)}</td>
      </tr>
      {occurrence.status === "Stalled" ? (
        <tr>
          <td colSpan={10}>
            <NaturalStallIntervention family="earthquake" occurrence={occurrence} mockMode={isAdminMockMode()} />
          </td>
        </tr>
      ) : null}
      </Fragment>
    );
  };

  const weatherRow = (occurrence: NaturalWeatherOccurrence) => {
    const status = translatedNaturalOccurrenceStatus(occurrence.status, t);
    const names = cityNames.get(occurrence.cityCode);
    return (
      <Fragment key={occurrence.id}>
      <tr>
        <td>
          <strong>{names?.city ?? occurrence.cityCode}</strong>
          <small className="muted-value"> {names?.country ?? occurrence.cityCode} · {occurrence.provider}</small>
        </td>
        <td>
          <strong>{formatCalendarDate(occurrence.targetDate, locale)}</strong>
          <small className="muted-value">{occurrence.timeZoneId}</small>
        </td>
        <td>
          <strong>{t("от {threshold}", { threshold: formatCelsius(occurrence.maximumThresholdCelsius, locale) })}</strong>
          <small className="muted-value">{t("прогноз {value}", { value: formatCelsius(occurrence.forecastMaximumCelsius, locale) })} · {formatProbabilityBps(occurrence.maximumBaseProbabilityBps, locale)}</small>
        </td>
        <td>
          <strong>{t("до {threshold}", { threshold: formatCelsius(occurrence.minimumThresholdCelsius, locale) })}</strong>
          <small className="muted-value">{t("прогноз {value}", { value: formatCelsius(occurrence.forecastMinimumCelsius, locale) })} · {formatProbabilityBps(occurrence.minimumBaseProbabilityBps, locale)}</small>
        </td>
        <td>
          <div className="natural-stack">
            <span>{translatedNaturalProbabilitySource(occurrence.probabilitySource, t)} · {t("{count} членов", { count: formatNumber(occurrence.ensembleMembers, locale) })}</span>
            {occurrence.fallbackReason === "None"
              ? <span className="muted-value">{occurrence.ensembleModel}</span>
              : (
                <span className="natural-stack">
                  <span className="natural-error">{translatedNaturalFallbackReason(occurrence.fallbackReason, t)}</span>
                  {/* The provider diagnostic is source prose: shown as detail, never translated and never a contract value. */}
                  {occurrence.fallbackDetail
                    ? <small className="muted-value" title={occurrence.fallbackDetail} lang="en">{occurrence.fallbackDetail}</small>
                    : null}
                </span>
              )}
          </div>
        </td>
        <td>
          <div className="natural-stack">
            <span>{occurrence.actualMaximumCelsius === null ? <span className="muted-value">{t("нет")}</span> : formatCelsius(occurrence.actualMaximumCelsius, locale)} · {resultBadge(occurrence.maximumResult)}</span>
            <span>{occurrence.actualMinimumCelsius === null ? <span className="muted-value">{t("нет")}</span> : formatCelsius(occurrence.actualMinimumCelsius, locale)} · {resultBadge(occurrence.minimumResult)}</span>
          </div>
        </td>
        <td><Badge tone={status.tone} dot>{status.label}</Badge></td>
        <td>{retries(occurrence)}</td>
        <td>{lastError(occurrence.lastError)}</td>
      </tr>
      {occurrence.status === "Stalled" ? (
        <tr>
          <td colSpan={9}>
            <NaturalStallIntervention family="weather" occurrence={occurrence} mockMode={isAdminMockMode()} />
          </td>
        </tr>
      ) : null}
      </Fragment>
    );
  };

  return (
    <div className="page-stack">
      <PageHeader
        eyebrow={t("Автоматика")}
        title={t("Природа")}
        description={t("Землетрясения и суточная температура: пороги и вероятности фиксируются при публикации, а расчёт выполняется только по подтверждённым данным источника.")}
        actions={<a className="button button--secondary" href="/admin/natural"><Icon name="refresh" width={16} height={16} /> {t("Обновить")}</a>}
      />
      <div className="summary-row">
        <Stat label={t("Активные страны")} value={formatNumber(activeCountries, locale)} hint={t("из {total}", { total: formatNumber(config.countries.length, locale) })} tone={activeCountries ? "positive" : "warning"} />
        <Stat label={t("Активные города")} value={formatNumber(activeCities, locale)} hint={t("из {total}", { total: formatNumber(config.cities.length, locale) })} tone={activeCities ? "positive" : "warning"} />
        <Stat label={t("События каталога")} value={formatNumber(earthquakes.observationCount, locale)} hint={t("границы стран · {version}", { version: config.geoVersion })} tone="info" />
        <Stat label={t("Требуют внимания")} value={formatNumber(attention, locale)} hint={t("резервных вероятностей · {count}", { count: formatNumber(fallbacks, locale) })} tone={attention ? "warning" : "positive"} />
      </div>

      <section className="panel panel--flush" aria-labelledby="natural-earthquakes-heading">
        <div className="panel__header">
          <div>
            <h2 id="natural-earthquakes-heading">{t("Землетрясения · окна по странам")}</h2>
            <p>{t("Порог, вероятность и формулировка зафиксированы при публикации. Досрочно выполненное условие не является расчётом.")}</p>
          </div>
          <Badge tone="neutral" dot>{t("Окон · {count}", { count: formatNumber(earthquakes.occurrences.length, locale) })}</Badge>
        </div>
        <div className="table-scroll">
          <table className="data-table natural-table">
            <thead>
              <tr>
                <th>{t("Страна")}</th>
                <th>{t("Период")}</th>
                <th>{t("Порог магнитуды")}</th>
                <th>{t("Порог количества")}</th>
                <th>{t("Фильтр каталога")}</th>
                <th>{t("Условие выполнено")}</th>
                <th>{t("Итоговое наблюдение")}</th>
                <th>{t("Статус")}</th>
                <th>{t("Повторы")}</th>
                <th>{t("Последняя ошибка")}</th>
              </tr>
            </thead>
            <tbody>{earthquakes.occurrences.map(earthquakeRow)}</tbody>
            {!earthquakes.occurrences.length ? <tbody><tr><td colSpan={10}><div className="table-empty"><strong>{t("Окон по землетрясениям нет")}</strong><span>{t("Автоматика создаст рынки на следующий календарный месяц по активным странам.")}</span></div></td></tr></tbody> : null}
          </table>
        </div>
        {countriesWithoutCurrentWindow.length ? (
          <div className="table-footer">
            <span>{t("Без окна на текущий месяц · {count} из {total}: {countries}", {
              count: formatNumber(countriesWithoutCurrentWindow.length, locale),
              total: formatNumber(activeCountries, locale),
              countries: uncoveredCountryList,
            })}</span>
            <span>{t("Это штатное состояние, пока автоматика выключена, окно создания уже прошло, история ещё неполная или медиана истории округляется ниже 1.")}</span>
          </div>
        ) : null}
      </section>

      <section className="panel panel--flush" aria-labelledby="natural-ingestion-heading">
        <div className="panel__header">
          <div>
            <h2 id="natural-ingestion-heading">{t("Каталог источника")}</h2>
            <p>{t("Окно считается завершённым только после чтения уже закончившегося периода; текущий месяц перечитывается каждый цикл.")}</p>
          </div>
          <Badge tone={earthquakes.ingestion.some((window) => window.lastError) ? "warning" : "positive"} dot>
            {t("Окон · {count}", { count: formatNumber(earthquakes.ingestion.length, locale) })}
          </Badge>
        </div>
        <div className="table-scroll">
          <table className="data-table natural-table">
            <thead>
              <tr>
                <th>{t("Провайдер")}</th>
                <th>{t("Окно")}</th>
                <th>{t("Фильтр каталога")}</th>
                <th>{t("Событий сохранено")}</th>
                <th>{t("Завершено")}</th>
                <th>{t("Последний успех")}</th>
                <th>{t("Повторы")}</th>
                <th>{t("Последняя ошибка")}</th>
              </tr>
            </thead>
            <tbody>
              {earthquakes.ingestion.map((window) => (
                <tr key={`${window.provider}:${window.windowStart}`}>
                  <td><strong>{window.provider}</strong><small className="muted-value">{window.geoVersion}</small></td>
                  <td><LocalDateTime value={window.windowStart} /><small className="muted-value">→ <LocalDateTime value={window.windowEnd} /></small></td>
                  <td>{t("магнитуда не ниже {value}", { value: formatMagnitude(window.minimumMagnitude, locale) })}</td>
                  <td><strong>{formatNumber(window.eventsStored, locale)}</strong></td>
                  <td>{window.completedAt ? <LocalDateTime value={window.completedAt} /> : <Badge tone="info">{t("Открыто")}</Badge>}</td>
                  <td>{window.lastSuccessAt ? <LocalDateTime value={window.lastSuccessAt} /> : <span className="muted-value">{t("нет")}</span>}</td>
                  <td>{retries(window)}</td>
                  <td>{lastError(window.lastError)}</td>
                </tr>
              ))}
            </tbody>
            {!earthquakes.ingestion.length ? <tbody><tr><td colSpan={8}><div className="table-empty"><strong>{t("Каталог ещё не читался")}</strong><span>{t("Первое окно появится после запуска обработчика.")}</span></div></td></tr></tbody> : null}
          </table>
        </div>
      </section>

      <section className="panel panel--flush" aria-labelledby="natural-weather-heading">
        <div className="panel__header">
          <div>
            <h2 id="natural-weather-heading">{t("Температура · целевые сутки")}</h2>
            <p>{t("Порог получен округлением прогноза, а фактическое значение при расчёте не округляется.")}</p>
          </div>
          <Badge tone={fallbacks ? "warning" : "neutral"} dot>{t("Суток · {count}", { count: formatNumber(weather.occurrences.length, locale) })}</Badge>
        </div>
        <div className="table-scroll">
          <table className="data-table natural-table">
            <thead>
              <tr>
                <th>{t("Город")}</th>
                <th>{t("Целевые сутки")}</th>
                <th>{t("Порог максимума")}</th>
                <th>{t("Порог минимума")}</th>
                <th>{t("Источник вероятности")}</th>
                <th>{t("Фактическое значение")}</th>
                <th>{t("Статус")}</th>
                <th>{t("Повторы")}</th>
                <th>{t("Последняя ошибка")}</th>
              </tr>
            </thead>
            <tbody>{weather.occurrences.map(weatherRow)}</tbody>
            {!weather.occurrences.length ? <tbody><tr><td colSpan={9}><div className="table-empty"><strong>{t("Суток по температуре нет")}</strong><span>{t("Автоматика создаст рынки на следующие местные сутки по активным городам.")}</span></div></td></tr></tbody> : null}
          </table>
        </div>
      </section>

      <section className="panel panel--flush" aria-labelledby="natural-activation-heading">
        <div className="panel__header">
          <div>
            <h2 id="natural-activation-heading">{t("Активация покрытия")}</h2>
            <p>{t("Активация решает только, откроет ли автоматика следующий период. Уже созданные окна доходят до расчёта.")}</p>
          </div>
          <Badge tone="info" dot>{t("Границы стран · {version}", { version: config.geoVersion })}</Badge>
        </div>
        <NaturalActivationTable countries={config.countries} cities={config.cities} mockMode={isAdminMockMode()} />
      </section>
    </div>
  );
}
