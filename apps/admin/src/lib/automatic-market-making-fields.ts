export type AutomaticFieldKind = "boolean" | "atoms" | "integer" | "decimal" | "percent";
export type AutomaticFieldSection = "p2p" | "general" | "lmsr" | "risk" | "switching";
export interface AutomaticField {
  key: string;
  label: string;
  tip: string;
  kind: AutomaticFieldKind;
  section: AutomaticFieldSection;
  min?: number;
  max?: number;
  step?: number;
}

/** Values in inputs are VUSD/percent; adapters own conversion to API atoms/fractions. */
export const automaticFields: readonly AutomaticField[] = [
  { key: "p2pEnabled", label: "P2P включён", tip: "Разрешает торговлю между участниками в этом рынке.", kind: "boolean", section: "p2p" },
  { key: "feeEnabled", label: "Торговая комиссия включена", tip: "Включает или отключает торговую комиссию для этого рынка.", kind: "boolean", section: "p2p" },
  { key: "tradingFeeRate", label: "Торговая комиссия (%)", tip: "Процент от стоимости исполненной части заявки. Неисполненное количество комиссией не облагается.", kind: "percent", section: "p2p", min: 0, max: 100, step: 0.0001 },
  { key: "minimumOrderAtoms", label: "Минимальная заявка", tip: "Минимальная стоимость новой заявки. Существующие заявки сохраняют свои условия.", kind: "atoms", section: "p2p", min: 0.0001, step: 0.0001 },
  { key: "maximumOrderAtoms", label: "Максимальная заявка", tip: "Максимальная стоимость новой заявки. Увеличение разрешает более крупные заявки участников.", kind: "atoms", section: "p2p", min: 0.0001, step: 0.0001 },
  { key: "priceTickAtoms", label: "Шаг цены", tip: "Минимальный шаг котируемой и исполняемой цены.", kind: "atoms", section: "p2p", min: 0.0001, max: 0.1, step: 0.0001 },
  { key: "automaticEnabled", label: "Automatic включён", tip: "Включает Smart MM и автоматическое сопоставление P2P-заявок для этого рынка.", kind: "boolean", section: "general" },
  { key: "autoMmActivation", label: "Автоактивация Smart MM", tip: "Разрешает Smart MM автоматически предоставлять ликвидность, когда достаточная P2P-ликвидность отсутствует.", kind: "boolean", section: "general" },
  { key: "autoMmDeactivation", label: "Автоотключение Smart MM", tip: "Автоматически останавливает новые исполнения Smart MM, когда пользовательской ликвидности достаточно.", kind: "boolean", section: "general" },
  { key: "riskReductionPriority", label: "Приоритет снижения риска", tip: "Даёт приоритет допустимым сделкам MM, уменьшающим существующую экспозицию компании.", kind: "boolean", section: "general" },
  { key: "partialFill", label: "Частичное исполнение", tip: "Разрешает немедленное исполнение части клиентской заявки, если исполнить весь объём невозможно.", kind: "boolean", section: "general" },
  { key: "keepUnfilledOrders", label: "Сохранять остаток заявки", tip: "Размещает оставшееся количество подходящих лимитных заявок в книге заявок.", kind: "boolean", section: "general" },
  { key: "guaranteedLossProtection", label: "Защита от гарантированного убытка", tip: "Не позволяет Smart MM создать позицию с гарантированно отрицательным торговым результатом при обоих исходах YES и NO.", kind: "boolean", section: "general" },
  { key: "lmsrB", label: "LMSR b", tip: "Управляет чувствительностью цены и глубиной ликвидности. Меньшее b ускоряет реакцию цен и ограничивает экспозицию. Большее b увеличивает глубину и требует больше риск-капитала.", kind: "decimal", section: "lmsr", min: 1, max: 1_000_000, step: 0.0001 },
  { key: "initialYesPriceAtoms", label: "Начальная цена YES", tip: "Начальная цена YES до первого исполнения Smart MM.", kind: "atoms", section: "lmsr", min: 0.01, max: 0.99, step: 0.0001 },
  { key: "minimumPriceAtoms", label: "Минимальная цена Smart MM", tip: "Минимальная цена одного контракта, которую может котировать Smart MM.", kind: "atoms", section: "lmsr", min: 0.01, max: 0.99, step: 0.0001 },
  { key: "maximumPriceAtoms", label: "Максимальная цена Smart MM", tip: "Максимальная цена одного контракта, которую может котировать Smart MM.", kind: "atoms", section: "lmsr", min: 0.01, max: 0.99, step: 0.0001 },
  { key: "capitalAtoms", label: "Обеспечение Smart MM", tip: "Капитал, выделенный для покрытия обязательств Smart MM. Зарезервированный капитал недоступен другим рынкам.", kind: "atoms", section: "risk", min: 0, step: 0.0001 },
  { key: "globalRiskLimitAtoms", label: "Совокупный лимит риска", tip: "Максимальная суммарная торговая экспозиция по всем рынкам.", kind: "atoms", section: "risk", min: 0, step: 0.0001 },
  { key: "categoryRiskLimitAtoms", label: "Лимит риска категории", tip: "Максимальная суммарная торговая экспозиция Smart MM в этой категории.", kind: "atoms", section: "risk", min: 0, step: 0.0001 },
  { key: "eventRiskLimitAtoms", label: "Лимит риска события", tip: "Максимальный потенциальный торговый убыток Smart MM по этому событию.", kind: "atoms", section: "risk", min: 0, step: 0.0001 },
  { key: "maxMmFillPerOrderAtoms", label: "Лимит MM на одну заявку", tip: "Максимальная общая стоимость исходной клиентской заявки, которую Smart MM может исполнить за счёт ликвидности компании.", kind: "atoms", section: "risk", min: 0, step: 0.0001 },
  { key: "maxMmExposurePerUserAtoms", label: "Лимит MM на пользователя", tip: "Ограничивает объём ликвидности компании, который один пользователь может использовать за настроенный период.", kind: "atoms", section: "risk", min: 0, step: 0.0001 },
  { key: "userExposureWindowSeconds", label: "Период лимита пользователя (сек.)", tip: "Период, за который учитывается использованная пользователем ликвидность компании. Открытые обязательства не исчезают при смене периода.", kind: "integer", section: "risk", min: 1, max: 2_678_400, step: 1 },
  { key: "dailyVolumeLimitAtoms", label: "Дневной лимит объёма", tip: "Максимальный исполненный торговый объём за текущие сутки.", kind: "atoms", section: "risk", min: 0, step: 0.0001 },
  { key: "monthlyVolumeLimitAtoms", label: "Месячный лимит объёма", tip: "Максимальный исполненный торговый объём за текущий месяц.", kind: "atoms", section: "risk", min: 0, step: 0.0001 },
  { key: "dailyStopLossAtoms", label: "Дневной стоп-лосс", tip: "Максимальный реализованный торговый убыток за одни сутки.", kind: "atoms", section: "risk", min: 0, step: 0.0001 },
  { key: "monthlyStopLossAtoms", label: "Месячный стоп-лосс", tip: "Максимальный реализованный торговый убыток за один месяц.", kind: "atoms", section: "risk", min: 0, step: 0.0001 },
  { key: "autoSwitching", label: "Автопереключение Smart MM", tip: "Автоматически регулирует участие Smart MM в зависимости от доступной P2P-ликвидности.", kind: "boolean", section: "switching" },
  { key: "p2pStandbyThreshold", label: "Порог ожидания P2P (%)", tip: "Доля P2P-исполнения, при которой Smart MM может временно прекратить предоставление ликвидности.", kind: "percent", section: "switching", min: 0, max: 100, step: 0.01 },
  { key: "p2pReactivationThreshold", label: "Порог возврата Smart MM (%)", tip: "Доля P2P-исполнения, ниже которой Smart MM может возобновить поддержку ликвидности.", kind: "percent", section: "switching", min: 0, max: 100, step: 0.01 },
  { key: "evaluationWindowSeconds", label: "Окно оценки ликвидности (сек.)", tip: "Период, за который рассчитываются последние показатели P2P-ликвидности.", kind: "integer", section: "switching", min: 1, max: 86_400, step: 1 },
  { key: "minimumOrdersForEvaluation", label: "Минимум заявок для оценки", tip: "Минимальное количество подходящих заявок для оценки автоматического переключения.", kind: "integer", section: "switching", min: 1, max: 100_000, step: 1 },
  { key: "minimumP2pDepth", label: "Минимальная глубина P2P", tip: "Минимальная немедленно исполнимая P2P-ликвидность, необходимая для сохранения Smart MM в режиме ожидания.", kind: "integer", section: "switching", min: 0, max: 1_000_000, step: 1 },
  { key: "maximumSpreadAtoms", label: "Максимальный допустимый спред", tip: "Максимальный допустимый спред для оценки качества P2P-ликвидности.", kind: "atoms", section: "switching", min: 0, max: 0.98, step: 0.0001 },
  { key: "automaticReentry", label: "Автоматический возврат", tip: "Разрешает Smart MM возобновить предоставление ликвидности, если P2P-ликвидности недостаточно и все риск-лимиты соблюдены.", kind: "boolean", section: "switching" },
];

export const automaticSections = [
  { key: "overview", label: "Обзор рынков" },
  { key: "classic", label: "Classic MM" },
  { key: "p2p", label: "Настройки P2P" },
  { key: "automatic", label: "Настройки Automatic" },
  { key: "risk", label: "Мониторинг риска" },
  { key: "history", label: "История исполнений" },
] as const;
export type AutomaticSection = typeof automaticSections[number]["key"];

export const automaticInfo = {
  mode: "Выбирает режим исполнения для этого рынка. Переключение меняет исполнение новых заявок, сохраняя открытые позиции и финансовые обязательства.",
  pricing: "Математический алгоритм ценообразования Smart MM. LMSR автоматически меняет цены YES и NO на основе исполненного количества контрактов.",
  priority: "Определяет, какой источник ликвидности используется первым. P2P First проверяет пользовательские заявки до использования ликвидности компании.",
  initialNo: "Автоматически рассчитывается как 1 минус начальная цена YES.",
  theoretical: "Теоретическая граница убытка стандартного LMSR. Фактическая экспозиция Automatic независимо проверяется Risk Engine.",
  inheritFee: "Использует торговую комиссию по умолчанию для категории этого рынка.",
} as const;
