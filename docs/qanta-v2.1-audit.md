# Qanta v2.1 — сопоставление ТЗ, реализации и UX

Дата аудита: 2026-08-11

Источник требований: `Qanta_Логика_работы_продукта_v2.1_RU.md`

## Резюме

Основной launch-path приведён близко к ТЗ v2.1: часовые рынки BTC/USDT и ETH/USDT, виртуальный VUSD, полностью обеспеченная торговля между участниками, создание полного набора из двух встречных BUY-заявок, fail-closed результат по двум подтверждениям Binance Spot, пятиминутная задержка выплаты и выключенный System MM. Собственные immutable fills уже дают настоящую историю цены контракта и live-стакан без ClickHouse.

Это ещё не production sign-off. Главные блокеры — отсутствующий контур споров, отсутствие persisted global safe-stop при расхождении сверки и отсутствие maker/checker для включения System MM и увеличения риска. Подтверждение результата вторым администратором уже реализовано и к этому пробелу не относится.

Обозначения:

- **Выполнено** — требование присутствует в текущем пользовательском или операционном пути.
- **Частично** — безопасная основа есть, но часть требуемого сценария или интерфейса отсутствует.
- **Не реализовано** — требование нельзя принимать для production.
- **Будущий этап** — функция по самому ТЗ должна оставаться выключенной на запуске.

## Матрица требований v2.1

| Область ТЗ | Статус | Фактическое состояние |
| --- | --- | --- |
| Launch scope: BTC/USDT и ETH/USDT, период 1 час | **Выполнено** | Hourly automation поддерживает только два launch-инструмента и заранее создаёт несколько абсолютных UTC-окон. SOL/XRP/BNB и другие периоды не включены. |
| Точный вопрос, UTC-интервал и правило равенства | **Выполнено** | В заголовке фиксируются начало и конец окна; `close > open → UP`, `close <= open → NOT_UP`. |
| Binance Spot, финальная свеча, повторная проверка | **Выполнено** | Primary `api.binance.com` и verification `data-api.binance.vision` должны вернуть совпадающую точную `1h` OHLCV-свечу; проверяются окно, timestamps, provider и symbol identity. Ошибка, неполнота или расхождение оставляют job на retry. |
| Не подменять источник и не делать timeout-void | **Выполнено** | Binance — default; `Mock` допустим только для явно mock-рынков/тестов. Недоступность провайдера не превращается в void и не приводит к выплате. |
| Версии исправленного предварительного результата и post-final correction | **Не реализовано** | Успешная исходная свеча и evidence сохраняются, но нет цепочки immutable revisions, отдельного correction/compensation workflow и полноценного operator incident при исправлении Binance. |
| `1 VUSD = 10 000 atoms`, payout выигравшего контракта `1 VUSD` | **Выполнено** | Каноническая экономика и API используют integer atoms; VUSD обозначен как виртуальный баланс без денежной стоимости. |
| Один стартовый грант `10 000 VUSD` | **Выполнено** | Грант `100 000 000 atoms` создаётся с устойчивым per-user idempotency key; повтор команды не создаёт второй journal. |
| Полное обеспечение, без margin/naked short | **Выполнено** | BUY резервирует VUSD, SELL — свободное количество позиции; settlement проверяет collateral, supply и payout vector. |
| CLOB, price-time priority, partial fills, self-trade prevention | **Выполнено** | Поддержаны GTC/IOC, частичное исполнение, цена resting order, последовательность по цене и времени. Self-trade завершает taker безопасно и сохраняется для idempotent replay. |
| Создание полного набора участниками | **Выполнено для бинарных рынков** | BUY одного исхода может исполниться против BUY другого пользователя по противоположному исходу, если суммы лимитов хватает до `1 VUSD`. Создаются две связанные legs `CompleteSetMint`, collateral и supply увеличиваются атомарно; при сумме выше `1 VUSD` улучшение получает поздний taker. |
| Исполнимая цена из полного набора | **Выполнено** | Public market summary учитывает implied ask `1 VUSD − opposite bid`; web объединяет прямые asks и противоположные participant bids, показывает метку «набор» и использует эту глубину в quick/limit ticket. |
| Диапазон цены `0,01–0,99 VUSD` | **Выполнено** | Граница `100..9900 atoms` одинаково проверяется domain-кодом и PostgreSQL constraints для orders/fills. |
| Максимум `25 VUSD` на пользовательскую заявку | **Выполнено** | Backend отклоняет пользовательский notional выше `250 000 atoms` до резервирования; UI выполняет предварительную проверку. |
| Quick buy/sell, price guard и честный partial-fill preview | **Выполнено в основном** | Ticket строит preview по реальной глубине, показывает ожидаемый fill, VWAP, максимальный резерв и отправляет IOC. Лимитная заявка вынесена в расширенный режим. |
| Комиссия на фактическое исполнение | **Выполнено для launch-ставки 0** | Trading fees равны нулю, поэтому удержания нет. Отдельный fee read model и versioned fee policy потребуются до ненулевой ставки. |
| Неизменность правил после первой сделки | **Выполнено на текущей API-поверхности** | После создания market нет команды, меняющей rules/outcomes/source/economics действующего рынка. Для production всё равно нужен полный immutable admin trail и защита от прямых операторских изменений БД. |
| Закрытие в установленное время и освобождение резервов | **Частично** | Hourly worker и общий lifecycle для не-hourly рынков открывают/закрывают due markets, отменяют остатки orders и освобождают резервы. Автоматически снятый остаток получает статус `Cancelled`, а не требуемый пользовательский статус `Expired`. |
| Generic manual lifecycle | **Выполнено в базовом виде** | Не-hourly scheduled markets автоматически открываются; due markets проходят closing, отмену открытых orders и close. Обработка bounded, idempotent и изолирует ошибку одного рынка от других. |
| Полная продуктовая шкала lifecycle | **Частично** | Технические статусы Draft/Scheduled/Open/Suspended/Closing/Closed/Resolving/Settling/Settled/Cancelled покрывают основной переход, но Observation/WaitingData/ChallengeWindow/Disputed отдельно не моделируются. |
| Предварительный результат, evidence и второй подтверждающий | **Выполнено в базовом виде** | Public read model показывает method/status/winner/payout vector/evidence/source/timestamps. Автор resolution preview не может подтвердить собственный результат; подтверждение пишет actor event. |
| Пятиминутное окно до выплаты | **Выполнено как safety gate** | Settlement выбирает только confirmed resolution, для которого прошло не менее 5 минут после proposal/confirmation. Пользовательского dispute API ещё нет, поэтому это пока задержка выплаты, а не полноценное окно оспаривания. |
| Dispute eligibility, одна заявка, reason, bond, review и блокировка payout | **Не реализовано** | Нет dispute entity/API/UI, проверки позиции на close, залога `max(5 VUSD, 1%)` с cap `100 VUSD`, operator workflow и accepted-dispute gate. |
| Void/нейтральный payout | **Выполнено** | Для void `10 000 atoms` детерминированно делятся между исходами; payout vector полного набора остаётся равен `1 VUSD`. |
| Идемпотентные order/grant/settlement операции | **Выполнено в коде и PostgreSQL smoke** | Order replay проверяет fingerprint до lifecycle guard; journals имеют idempotency keys; terminal settlement повторно не платит. Реальный Npgsql/API smoke подтвердил двухпользовательский complete-set mint и replay; конкурентные race-сценарии остаются отдельной приёмкой. |
| System MM выключен на запуске | **Выполнено** | `MarketMaker:Enabled=false` по умолчанию, seeder не создаёт MM quotes/config, API не позволяет public source `MarketMaker`, admin не может включить per-market MM при выключенном runtime. |
| Защита от stale System MM order | **Выполнено** | Order path сразу suspend-ит затронутый рынок при stale MM order. Worker с первого цикла и далее сканирует такие orders, suspend-ит рынок, отменяет открытые orders, включает kill switch/state error и пишет lifecycle + critical incident. |
| Maker/checker для System MM и повышения риска | **Не реализовано** | Dormant MM-код остаётся будущим этапом, но при будущем включении нет двух независимых approvals и утверждённого risk-capital gate. Resolution second-admin уже есть. |
| История рыночной цены | **Выполнено без ClickHouse** | `/history` строит bounded OHLC из собственных immutable fills в PostgreSQL: до 50 000 исходных fills и 500 точек на outcome, диапазоны `1h/1d/1w/1mo/all`, `no-store`. |
| Live стакан и сделки | **Выполнено** | `/book` возвращает `bookVersion`, агрегированные native levels и 50 последних fill legs в строгом порядке `createdAt/matchSequence/executionIndex`; SignalR обновляет public/private состояние, reconnect делает REST resync. |
| Realtime event contract | **Выполнено** | Неприказные public/private payloads сериализуются единообразно в camelCase; trade payload сохраняет execution grouping/order. Клиент дедуплицирует sequence и coalesced-refetch-ит snapshots. |
| Poison outbox / dead-letter | **Выполнено** | Retryable message сохраняет порядок до лимита; после `Realtime:OutboxMaxAttempts` остаётся durable dead-letter с `Attempts/LastError`, но больше не блокирует поздние события. Dashboard/jobs/audit показывают dead letters. |
| Баланс, orders, fills, positions и ledger history | **Частично** | Разделы разделены и не выдают принятую заявку за сделку. Нет отдельной истории завершённых позиций/комиссий, list endpoints ограничены 200 строками без cursor pagination, а portfolio скрывает позиции с нулевым quantity. |
| Reconciliation и глобальная безопасная остановка | **Не реализовано полностью** | Market reconciliation и атомарные settlement-инварианты есть, но drift не устанавливает persisted platform gate, одновременно запрещающий новые orders и payouts до явного восстановления. |
| Причина и аудит ручных действий | **Частично** | Lifecycle и block/unblock требуют содержательную причину; actor, target, before/after и time сохраняются через system outbox и видны в audit. Не все admin-команды покрыты этим контрактом, а WORM/внешнее неизменяемое хранилище отсутствует. |
| Разделение административных ролей | **Частично** | Для resolution enforced второй admin, но приложение в основном использует общую роль `Admin`; отдельных observer/support/risk/finance ролей и maker/checker для risk actions нет. |
| `Seed:Enabled=false` | **Выполнено как строгий no-op** | Seeder ничего не создаёт и не пополняет. Оператор обязан внешне provision-ить treasury, system collateral account, admin и категорию либо одновременно выключить hourly automation. |
| Rewards и собственный MM | **Будущий этап** | Публичный launch не должен обещать эти функции. Admin UI помечает System MM как feature-gated; rewards в MVP не включены. |
| Реальные деньги / KYC / вывод | **Вне MVP и физически отсутствует** | VUSD нельзя купить, вывести или обменять; платежного и on-chain контура нет. |

## Реальные котировки, график и ClickHouse

У Qanta есть две разные «текущие цены», и интерфейс теперь не смешивает их:

1. **Последняя рыночная цена** — цена реально исполненного контракта. Именно immutable fills формируют график.
2. **Исполнимая сейчас цена** — best ask/bid и доступная глубина. Для бинарного BUY в asks входит также противоположный participant bid через создание полного набора.

График показывает историю состоявшихся сделок, а рядом с ним ticket и стакан показывают актуальную исполнимую котировку. При отсутствии fills график использует явно помеченный baseline/перенос последней цены, но не придумывает сделку. Отдельная линия открытых quotes непосредственно на графике пока не добавлена; это UX-улучшение, а не необходимость для торгового ядра.

ClickHouse на текущем масштабе не нужен: bounded PostgreSQL query ограничивает и объём исходных fills, и число отображаемых bucket points. Переход к аналитическому хранилищу имеет смысл только после измерения фактического retention, объёма и SLA, а не заранее.

Цены Polymarket/Kalshi нельзя подставлять как цену Qanta, если не совпадают формулировка вопроса, UTC-окно, источник результата и правила. Возможное развитие — явно подписанный comparison overlay. Spot BTC/ETH от Binance также должен быть отдельной серией и не заменять цену контракта.

## UX-аудит

### Что стало понятнее

- Единый бренд Qanta; VUSD заменил неоднозначные «кредиты», рядом есть `No cash value`.
- Главная объясняет, что заявка не равна сделке, исполнение может быть нулевым/частичным, а выигравший контракт погашается по `1 VUSD`.
- На рынке отдельно видны последняя сделка, «Купить сейчас», «Продать сейчас», глубина и live/reconnect state.
- Quick ticket использует настоящий стакан и price guard; limit ticket не перезаписывает вручную выбранную цену.
- Implied liquidity полного набора обозначена словом «набор», чтобы пользователь не принимал её за прямую SELL-заявку.
- Portfolio разделяет позиции, заявки, сделки и движения баланса; cancel UI принимает окончательный статус сервера и не обещает отмену при race с fill.
- Страница результата показывает winner, payout, evidence, source и время; график подписан как история исполненных контрактов.
- Tabs получили tabpanel/keyboard semantics; убраны неработающие search/bookmark/share/filter и псевдо-auth элементы.
- Mock-окна привязаны к текущему времени и арифметически согласованы; social preview и metadata приведены к бренду Qanta.
- Admin UI использует VUSD/atoms без ошибочного `cents`, требует reason для lifecycle и доступа пользователя, показывает outbox dead letters и явный launch-off gate System MM.

### Что ещё мешает пониманию

1. До появления dispute API публичный текст не должен создавать впечатление, что пользователь уже может подать спор: сейчас реальна только пятиминутная задержка settlement.
2. Sell ticket должен заранее показывать free quantity и максимальный объём продажи, а не объяснять превышение только серверной ошибкой.
3. Нужны завершённые позиции, payout/fee view и pagination истории; сейчас после settlement позиция с `quantity = 0` исчезает из portfolio.
4. Время следует показывать в timezone браузера; дополнительное локальное время сейчас жёстко задано как МСК, хотя UTC остаётся корректным источником истины.
5. Агрегированный публичный стакан включает собственную ликвидность пользователя и может сохранять resting order уже заблокированного аккаунта. Перед подтверждением полезно строить user-specific executable depth, иначе preview может обещать объём, который отфильтрует self-trade/access guard.
6. Открытые quotes на графике, если их добавить, нужно визуально отличать от fills и помечать как не гарантированные.
7. Нужны явные состояния «наблюдение», «ожидание данных», «окно оспаривания» и «спор» вместо части укрупнённых backend statuses.

## Блокеры до production-пилота

### P0 — обязательны до публичного production-пилота

1. **Полный dispute workflow:** eligibility по исполненной позиции на close, одна заявка на событие, reason, bond, auto-screening, operator accept/reject, accepted-dispute payout gate и неизменяемая история решения.
2. **Persisted global safe-stop:** результат reconciliation drift должен атомарно устанавливать общий read-only режим для новых orders и settlements; восстановление — только отдельной авторизованной процедурой с причиной.
3. **Maker/checker для будущего System MM и повышения риска:** отдельный risk capital, два разных approver, запрет обхода superadmin и immutable approval trail. Текущий second-admin для resolution сохраняется как уже реализованная защита.
4. **Административная неизменяемость:** покрыть reason/audit всеми критическими командами, сделать их атомарными с действием и выгружать в WORM/append-only хранилище; ввести раздельные observer/support/operator/risk/finance права.

### P1 — до расширения пилота

1. Versioned Binance evidence и correction/compensation workflow, включая operator alert при расхождении и сохранение всех предварительных версий.
2. Конкурентный PostgreSQL harness для advisory locks, simultaneous place, cancel-vs-fill и replay races. Fresh/upgrade migrations, constraints, execution-order index и реальный Npgsql/API complete-set service path уже прошли smoke; именно параллельные гонки пока не доказаны.
3. Усиление fill schema: уникальность `(ExecutionGroupId, ExecutionIndex)` и `(TakerOrderId, ExecutionIndex)`, решение по foreign keys order references и preflight для orphan legacy rows перед upgrade-backfill.
4. Семантика `Expired` для остатка заявки при закрытии рынка вместо `Cancelled`.
5. Завершённые позиции, payout/fee history, sellable quantity, cursor pagination и сохранение видимого realized PnL после settlement.
6. Полные lifecycle states и operator recovery для repeated processing error, unreliable node time и provider-data wait.
7. Нагрузочный тест history/book/realtime на ожидаемом объёме; ClickHouse вводить только по результатам измерения.

## Что подтверждено на реальном PostgreSQL

Отдельный smoke прошёл не только на in-memory provider:

- fresh apply всех семи migrations;
- проверка price/fill constraints, индексов и ожидаемо отклоняемых negative inserts;
- реальный API/Npgsql сценарий двух пользователей: resting BUY `YES 0,52` + IOC BUY `NO 0,50` исполнились как две mint legs `0,52 + 0,48`;
- проверены collateral, обе positions, balanced journals, mint movements и idempotent replay;
- upgrade с состояния до complete-set migration и её backfill;
- `EXPLAIN` использует execution-order index.

Этот smoke не заменяет параллельный race harness. Кроме того, перед production полезно добавить schema-уникальности для execution grouping/order references и preflight orphan rows перед backfill — эти остаточные риски перечислены в P1.

## Критерий завершения текущей итерации

Эта итерация закрывает launch-экономику, participant matching, безопасный Binance path, live contract data, lifecycle, System MM launch gate и основные UX-несоответствия. Она не закрывает перечисленные P0; до их реализации продукт следует называть локальным/закрытым demo-пилотом, а не production-ready рынком.
