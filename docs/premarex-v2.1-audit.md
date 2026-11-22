# Premarex v2.1 — сопоставление ТЗ, реализации и UX

Дополнение 4 ноября 2026: новый opt-in Automatic (Smart MM + P2P) описан в [контракте](automatic-market-making-contract.md) и [ADR 0007](adr/0007-smart-automatic-trading.md). Это отдельная LMSR-логика с собственным feature flag, изолированным капиталом, P2P-first и процентной комиссией для новых заявок. Исторический launch-аудит ниже не заменяет её критерии приёмки. Активация запрещена при смешанном rollout старых/новых API и Worker; production-активация в рамках разработки не выполняется.

Дополнение 22 октября 2026: [ADR 0005](adr/0005-automatic-market-maker-valuations.md) добавляет базовые автоматические оценки MM для пяти семейств. Расчёт/история/согласование реализованы отдельно от финансирования и активации. Статистическая калибровка и доходность не установлены; старые production-согласования не становятся автоматическими. Для каждого рынка нужны достаточные независимые данные и новое явное согласование версии модели. Центральный OFF сохраняется при смешанном развёртывании API/Worker.

Дата аудита: 2026-08-12

Источник требований: исторический документ `Qanta_Логика_работы_продукта_v2.1_RU.md`

Дополнение 9 октября 2026: отдельное ТЗ Market Making вводит центральный OFF по умолчанию, категории, общие лимиты исполнения, UTC-объём/P&L и управление одним SUPER_ADMIN. Оно описано в [новом контракте](market-making-contract.md) и [ADR 0003](adr/0003-central-market-making.md). Историческая матрица ниже относится к launch v2.1; центральное разрешение не заменяет капитал/оценку конкретного рынка и не означает production-активацию.

## Резюме

Проверка репозитория от 22 ноября 2026 года охватывает 86 строк сверки и изменения после `9e19cb0`. [Результат проверки и исправления](audit-remediation-2026-11-22.md)

Основной launch-path приведён близко к ТЗ v2.1: часовые рынки BTC/USDT и ETH/USDT, виртуальный VUSD, полностью обеспеченная торговля между участниками, создание полного набора из двух встречных BUY-заявок, fail-closed результат по двум подтверждениям Binance Spot, пятиминутная задержка выплаты и выключенный System MM. Собственные immutable fills уже дают настоящую историю цены контракта и live-стакан без ClickHouse.

Это ещё не production sign-off. Контур споров, persisted global safe-stop, correction/compensation, симметричный close-lock, `Expired`, отдельный риск-капитал MM и maker/checker реализованы. Остаются административная неизменяемость/WORM-аудит, разделение ролей и отдельное эксплуатационное решение о production-пилоте.

Обозначения:

- **Выполнено** — требование присутствует в текущем пользовательском или операционном пути.
- **Частично** — безопасная основа есть, но часть требуемого сценария или интерфейса отсутствует.
- **Не реализовано** — требование нельзя принимать для production.
- **Будущий этап** — функция по самому ТЗ должна оставаться выключенной на запуске.

## Матрица требований v2.1

| Область ТЗ | Статус | Фактическое состояние |
| --- | --- | --- |
| Launch scope: BTC/USDT и ETH/USDT, период 1 час | **Выполнено** | Hourly automation поддерживает только два launch-инструмента и создаёт текущий рынок непосредственно в начале UTC-часа. Будущие окна заранее не публикуются; SOL/XRP/BNB и другие периоды не включены. |
| Точный вопрос, UTC-интервал и правило равенства | **Выполнено** | В начале окна фиксируется неизменяемая strike-цена; финальная цена строго выше strike даёт `UP`, равная или меньшая — `NOT_UP`. Новые ставки принимаются первые 70% периода. |
| Binance Spot, финальная свеча, повторная проверка | **Выполнено** | Primary `api.binance.com` и verification `data-api.binance.vision` должны вернуть совпадающую точную `1h` OHLCV-свечу; проверяются окно, timestamps, provider и symbol identity. Ошибка, неполнота или расхождение оставляют job на retry. |
| Не подменять источник и не делать timeout-void | **Выполнено** | Binance — default; `Mock` допустим только для явно mock-рынков/тестов. Недоступность провайдера не превращается в void и не приводит к выплате. |
| Версии исправленного предварительного результата и post-final correction | **Частично** | Append-only correction/reaffirmation, two-admin confirm, новое окно спора и positive-only Treasury compensation после final реализованы. Автоматический monitor поздней ревизии свечи Binance и versioned `ReferenceCandle` ещё не реализованы. |
| `1 VUSD = 10 000 atoms`, payout выигравшего контракта `1 VUSD` | **Выполнено** | Каноническая экономика и API используют integer atoms; VUSD обозначен как виртуальный баланс без денежной стоимости. |
| Один стартовый грант `10 000 VUSD` | **Выполнено** | Грант `100 000 000 atoms` создаётся с устойчивым per-user idempotency key; повтор команды не создаёт второй journal. |
| Полное обеспечение, без margin/naked short | **Выполнено** | BUY резервирует VUSD, SELL — свободное количество позиции; settlement проверяет collateral, supply и payout vector. |
| CLOB, price-time priority, partial fills, self-trade prevention | **Выполнено** | Поддержаны GTC/IOC, частичное исполнение, цена resting order, последовательность по цене и времени. Self-trade завершает taker безопасно и сохраняется для idempotent replay. |
| Создание полного набора участниками | **Выполнено для бинарных рынков** | BUY одного исхода может исполниться против BUY другого пользователя по противоположному исходу, если суммы лимитов хватает до `1 VUSD`. Создаются две связанные legs `CompleteSetMint`, collateral и supply увеличиваются атомарно; при сумме выше `1 VUSD` улучшение получает поздний taker. |
| Исполнимая цена из полного набора | **Выполнено** | Public market summary учитывает implied ask `1 VUSD − opposite bid`; web объединяет прямые asks и противоположные participant bids, показывает метку «набор» и использует эту глубину в quick/limit ticket. |
| Диапазон цены `0,01–0,99 VUSD` | **Выполнено** | Граница `100..9900 atoms` одинаково проверяется domain-кодом и PostgreSQL constraints для orders/fills. |
| Максимум `25 VUSD` на пользовательскую заявку | **Выполнено** | Backend отклоняет пользовательский notional выше `250 000 atoms` до резервирования; UI выполняет предварительную проверку. |
| Quick buy/sell, price guard и честный partial-fill preview | **Выполнено в основном** | Ticket строит preview по реальной глубине, показывает ожидаемый fill, VWAP, максимальный резерв и отправляет IOC. Лимитная заявка вынесена в расширенный режим. |
| Комиссия на фактическое исполнение | **Дополнено 2026-10-09** | [Trading Fees](trading-fees-contract.md): maker/taker, глобальные/категорийные версии, default taker 0.04/maker 0, атомарные отдельные Ledger-записи, резерв и прозрачный expense preview. Исторические нулевые комиссии сохраняются. |
| Неизменность правил после первой сделки | **Выполнено на текущей API-поверхности** | После создания market нет команды, меняющей rules/outcomes/source/economics действующего рынка. Для production всё равно нужен полный immutable admin trail и защита от прямых операторских изменений БД. |
| Закрытие в установленное время и освобождение резервов | **Выполнено** | Hourly worker, общий lifecycle и manual admin close используют единый advisory-lock/row-lock close path, переводят остатки orders в `Expired`, освобождают резервы и закрывают рынок только после повторной проверки отсутствия активных orders. Явная пользовательская отмена остаётся `Cancelled`. |
| Generic manual lifecycle | **Выполнено в базовом виде** | Не-hourly scheduled markets автоматически открываются; due markets проходят closing, отмену открытых orders и close. Обработка bounded, idempotent и изолирует ошибку одного рынка от других. |
| Полная продуктовая шкала lifecycle | **Частично** | Технические статусы Draft/Scheduled/Open/Suspended/Closing/Closed/Resolving/Settling/Settled/Cancelled покрывают основной переход, но Observation/WaitingData/ChallengeWindow/Disputed отдельно не моделируются. |
| Предварительный результат, evidence и второй подтверждающий | **Выполнено в базовом виде** | Public read model показывает method/status/winner/payout vector/evidence/source/timestamps. Автор resolution preview не может подтвердить собственный результат; подтверждение пишет actor event. |
| Пятиминутное окно до выплаты | **Выполнено** | Settlement выбирает только confirmed resolution, для которого прошло не менее 5 минут после proposal/confirmation; submit строго до границы окна сериализуется тем же market lock и pending/accepted dispute блокирует payout. |
| Dispute eligibility, одна заявка, reason, bond, review и блокировка payout | **Выполнено** | Есть append-only dispute/decision/incident, проверка положительной позиции на close, одна заявка на event+user, idempotency key, reason и bond `max(5 VUSD, ceil(1% exposure))` с cap `100 VUSD`. Pending dispute сразу блокирует payout; accept возвращает bond и открывает correction incident, reject переводит bond в Treasury. |
| Void/нейтральный payout | **Выполнено** | Для void `10 000 atoms` детерминированно делятся между исходами; payout vector полного набора остаётся равен `1 VUSD`. |
| Идемпотентные order/grant/settlement операции | **Выполнено в коде и PostgreSQL** | Order replay проверяет fingerprint до lifecycle guard; journals имеют idempotency keys; terminal settlement повторно не платит. Реальный Npgsql harness подтверждает concurrent complementary place и cancel-vs-fill через независимые connections. |
| System MM выключен на запуске | **Выполнено** | `MarketMaker:Enabled=false` по умолчанию, seeder не создаёт MM quotes/config, API не позволяет public source `MarketMaker`, admin не может включить per-market MM при выключенном runtime. |
| Защита от stale System MM order | **Выполнено** | Order path сразу suspend-ит затронутый рынок при stale MM order. Worker с первого цикла и далее сканирует такие orders, suspend-ит рынок, отменяет открытые orders, включает kill switch/state error и пишет lifecycle + critical incident. |
| Maker/checker для System MM и повышения риска | **Реализовано для выбранных рынков** | Отдельный Treasury-funded кошелёк, точное предложение и подтверждение другим администратором, контроль версий, идемпотентность, лимит худшего исхода и общий бюджет пилота. Автопополнений нет. |
| Технический пилот System MM на выбранных рынках | **Реализовано для тестового контура** | Атомарная замена котировок, остановка, implied liquidity, риск-капитал и PostgreSQL-сценарии описаны в [пилоте](market-maker-pilot.md). Runtime по умолчанию выключен, общий лимит по умолчанию нулевой. 7 октября 2026 оператор включил серверный runtime с лимитом 1 000 000 VUSD и согласовал отдельную настройку всех типов рынков. Финансирование и котировки каждого рынка требуют своего согласования; массовый запуск не выполняется. |
| История рыночной цены | **Выполнено без ClickHouse** | `/history` строит bounded OHLC из собственных immutable fills в PostgreSQL: до 50 000 исходных fills и 500 точек на outcome, диапазоны `1h/1d/1w/1mo/all`, `no-store`. |
| Live стакан и сделки | **Выполнено** | `/book` возвращает `bookVersion`, агрегированные native levels и 50 последних fill legs в строгом порядке `createdAt/matchSequence/executionIndex`; SignalR обновляет public/private состояние, reconnect делает REST resync. |
| Realtime event contract | **Выполнено** | Неприказные public/private payloads сериализуются единообразно в camelCase; trade payload сохраняет execution grouping/order. Клиент дедуплицирует sequence и coalesced-refetch-ит snapshots. |
| Poison outbox / dead-letter | **Выполнено** | Retryable message сохраняет порядок до лимита; после `Realtime:OutboxMaxAttempts` остаётся durable dead-letter с `Attempts/LastError`, но больше не блокирует поздние события. Dashboard/jobs/audit показывают dead letters. |
| Баланс, orders, fills, positions и ledger history | **Частично** | Разделы разделены и не выдают принятую заявку за сделку. Нет отдельной истории завершённых позиций/комиссий, list endpoints ограничены 200 строками без cursor pagination, а portfolio скрывает позиции с нулевым quantity. |
| Reconciliation и глобальная безопасная остановка | **Выполнено** | Drift атомарно устанавливает persisted platform gate под exclusive advisory lock. Place, provisioning и settlement используют shared gate и fail closed; cancel/expire остаются доступны. Recovery требует clean reconciliation, администратора и причину. |
| Причина и аудит ручных действий | **Частично** | Lifecycle и block/unblock требуют содержательную причину; actor, target, before/after и time сохраняются через system outbox и видны в audit. Не все admin-команды покрыты этим контрактом, а WORM/внешнее неизменяемое хранилище отсутствует. |
| Разделение административных ролей | **Частично** | Для resolution enforced второй admin, но приложение в основном использует общую роль `Admin`; отдельных observer/support/risk/finance ролей и maker/checker для risk actions нет. |
| Назначение дополнительных администраторов | **Выполнено** | Действующий админ назначает незаблокированный password-аккаунт через `/admin/users`, с CSRF, причиной и атомарным аудитом. Старые cookies назначенного пользователя отклоняются, требуется повторный вход. Bootstrap работает с одним админом; детальные роли и снятие прав не добавлены. |
| `Seed:Enabled=false` | **Выполнено как строгий no-op** | Seeder ничего не создаёт и не пополняет. Оператор обязан внешне provision-ить treasury, system collateral account, admin и категорию либо одновременно выключить hourly automation. |
| Rewards и собственный MM | **Будущий этап** | Публичный launch не должен обещать эти функции. Admin UI помечает System MM как feature-gated; rewards в MVP не включены. |
| Реальные деньги / KYC / вывод | **Реальные деньги вне MVP; операционные модули добавлены** | KYC, поддержка и заявки на платежи описаны в [контракте админки](admin-panel-contract.md). Исполнение платежей закрыто до согласования провайдера и финансовых правил; VUSD нельзя купить, вывести или обменять. |

## Реальные котировки, график и ClickHouse

У Premarex есть две разные «текущие цены», и интерфейс теперь не смешивает их:

1. **Последняя рыночная цена** — цена реально исполненного контракта. Именно immutable fills формируют график.
2. **Исполнимая сейчас цена** — best ask/bid и доступная глубина. Для бинарного BUY в asks входит также противоположный participant bid через создание полного набора.

График показывает историю состоявшихся сделок, а рядом с ним ticket и стакан показывают актуальную исполнимую котировку. При отсутствии fills график использует явно помеченный baseline/перенос последней цены, но не придумывает сделку. Отдельная линия открытых quotes непосредственно на графике пока не добавлена; это UX-улучшение, а не необходимость для торгового ядра.

ClickHouse на текущем масштабе не нужен: bounded PostgreSQL query ограничивает и объём исходных fills, и число отображаемых bucket points. Переход к аналитическому хранилищу имеет смысл только после измерения фактического retention, объёма и SLA, а не заранее.

Цены Polymarket/Kalshi нельзя подставлять как цену Premarex, если не совпадают формулировка вопроса, UTC-окно, источник результата и правила. Возможное развитие — явно подписанный comparison overlay. Spot BTC/ETH от Binance также должен быть отдельной серией и не заменять цену контракта.

## UX-аудит

### Что стало понятнее

- Единый бренд Premarex; VUSD заменил неоднозначные «кредиты», рядом есть `No cash value`.
- Главная объясняет, что заявка не равна сделке, исполнение может быть нулевым/частичным, а выигравший контракт погашается по `1 VUSD`.
- На рынке отдельно видны последняя сделка, «Купить сейчас», «Продать сейчас», глубина и live/reconnect state.
- Quick ticket использует настоящий стакан и price guard; limit ticket не перезаписывает вручную выбранную цену.
- Implied liquidity полного набора обозначена словом «набор», чтобы пользователь не принимал её за прямую SELL-заявку.
- Portfolio разделяет позиции, заявки, сделки и движения баланса; cancel UI принимает окончательный статус сервера и не обещает отмену при race с fill.
- Страница результата показывает winner, payout, evidence, source и время; график подписан как история исполненных контрактов.
- Tabs получили tabpanel/keyboard semantics; убраны неработающие search/bookmark/share/filter и псевдо-auth элементы.
- Mock-окна привязаны к текущему времени и арифметически согласованы; social preview и metadata приведены к бренду Premarex.
- Admin UI использует VUSD/atoms без ошибочного `cents`, требует reason для lifecycle и доступа пользователя, показывает outbox dead letters и явный launch-off gate System MM.

### Что ещё мешает пониманию

1. Sell ticket должен заранее показывать free quantity и максимальный объём продажи, а не объяснять превышение только серверной ошибкой.
2. Нужны завершённые позиции, payout/fee view и pagination истории; сейчас после settlement позиция с `quantity = 0` исчезает из portfolio.
3. Время следует показывать в timezone браузера; дополнительное локальное время сейчас жёстко задано как МСК, хотя UTC остаётся корректным источником истины.
4. Агрегированный публичный стакан включает собственную ликвидность пользователя и может сохранять resting order уже заблокированного аккаунта. Перед подтверждением полезно строить user-specific executable depth, иначе preview может обещать объём, который отфильтрует self-trade/access guard.
5. Открытые quotes на графике, если их добавить, нужно визуально отличать от fills и помечать как не гарантированные.
6. Нужны явные состояния «наблюдение» и «ожидание данных» вместо части укрупнённых backend statuses. Dispute CTA, собственный статус спора и публичный payout-paused badge уже добавлены.

## Блокеры до production-пилота

### P0 — обязательны до публичного production-пилота

1. **Эксплуатационное согласование System MM:** механизм отдельного капитала, двух администраторов и лимитов реализован; до production-активации нужны утверждённые суммы пилота и обновлённые совместимые API/Worker. Проверки нового механизма и порядок миграции — в [описании пилота](market-maker-pilot.md).
2. **Административная неизменяемость:** покрыть reason/audit всеми критическими командами, сделать их атомарными с действием и выгружать в WORM/append-only хранилище; ввести раздельные observer/support/operator/risk/finance права.

### P1 — до расширения пилота

1. Versioned Binance `ReferenceCandle` и автоматический operator alert при позднем расхождении источника. Ручной append-only correction/compensation workflow уже реализован.
2. Усиление fill schema: уникальность `(ExecutionGroupId, ExecutionIndex)` и `(TakerOrderId, ExecutionIndex)`, решение по foreign keys order references и preflight для orphan legacy rows перед upgrade-backfill.
3. Завершённые позиции, payout/fee history, sellable quantity, cursor pagination и сохранение видимого realized PnL после settlement.
4. Полные lifecycle states и operator recovery для repeated processing error, unreliable node time и provider-data wait.
5. Нагрузочный тест history/book/realtime на ожидаемом объёме; ClickHouse вводить только по результатам измерения.

## Что подтверждено на реальном PostgreSQL

Отдельный smoke прошёл не только на in-memory provider:

- fresh apply полного migration chain, включая dispute/correction/safe-stop schema и singleton seed;
- проверка price/fill constraints, индексов и ожидаемо отклоняемых negative inserts;
- реальный API/Npgsql сценарий двух пользователей: resting BUY `YES 0,52` + IOC BUY `NO 0,50` исполнились как две mint legs `0,52 + 0,48`;
- проверены collateral, обе positions, balanced journals, mint movements и idempotent replay;
- upgrade с состояния до complete-set migration и её backfill;
- `EXPLAIN` использует execution-order index.
- три независимых Npgsql race-сценария: concurrent complementary place/place, cancel-vs-fill и reused expire service против intervening cancel; проверены единственный допустимый terminal outcome, collateral, reserves и balanced journals.

Кроме того, перед production полезно добавить schema-уникальности для execution grouping/order references и preflight orphan rows перед backfill — эти остаточные риски перечислены в P1.

## Критерий завершения текущей итерации

Эта итерация закрывает launch-экономику, participant matching, безопасный Binance path, dispute/correction, global safe-stop, реальные concurrency races, lifecycle, System MM launch gate и основные UX-несоответствия. Она не закрывает оставшиеся P0 по административному контролю; до их реализации продукт следует называть локальным/закрытым demo-пилотом, а не production-ready рынком.
