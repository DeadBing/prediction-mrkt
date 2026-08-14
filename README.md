# Qanta — hourly prediction market MVP

Qanta — локальная demo-платформа часовых рынков BTC/USDT и ETH/USDT с виртуальным балансом VUSD, CLOB, портфелем, рейтингом прогнозистов и отдельной админкой. На старте сделки возможны только между участниками: системный маркет-мейкер отключён, платформа не выставляет собственные котировки и не гарантирует встречную сторону.

В бинарном рынке ликвидность может появиться не только из прямой продажи. BUY одного участника исполняется против BUY другого исхода, если оба лимита вместе покрывают `1 VUSD`: система атомарно блокирует обеспечение, создаёт полный набор и выдаёт каждому его контракт. При сумме лимитов выше `1 VUSD` улучшение цены получает более поздняя заявка, а не Qanta.

График цены контракта строится из собственных исполненных сделок: API агрегирует immutable fills в bounded OHLC-интервалы для диапазонов от часа до всей истории, а frontend обновляет ряд через realtime. Текущие best ask/bid и implied ask из противоположного participant bid показываются отдельно как исполнимая сейчас котировка. ClickHouse и внешний платный поставщик для этого масштаба не нужны.

Фишка MVP — автоматически создаваемые часовые рынки BTC/USDT и ETH/USDT: worker создаёт маркет в начале текущего UTC-часа, фиксирует цену открытия часовой свечи Binance в заголовке и принимает ставки первые 70% периода. Рынок остаётся на главной до конца часа. Исход сравнивает итоговую цену Binance Spot с этой зафиксированной ценой и публикуется только после двух совпавших подтверждений точной часовой свечи. Binance включён по умолчанию и работает fail-closed: ошибка, расхождение подтверждений или несовпадение identity провайдера с `market.SourceProvider` оставляет результат на retry. `Mock` предназначен только для явно mock-рынков и тестов.

## Стек

- .NET 10 / ASP.NET Core / EF Core / Npgsql
- Next.js 16 / React 19 / TypeScript
- PostgreSQL 18, MinIO, Mailpit
- Docker Compose и nginx gateway

## Локальный запуск

1. Скопируйте `.env.example` в `.env` и обязательно замените оба `replace-with-...` пароля уникальными секретами (не менее 16 символов, верхний/нижний регистр, цифра и символ).
2. Выполните `docker compose up --build`.
3. Откройте `http://localhost:8080`; админка доступна по `http://localhost:8080/admin`.
4. Чтобы локально увидеть события экономического календаря из скрейпер-контракта (без обращения к Forex Factory): `COMPOSE_PROFILES=calendar-demo ECONOMIC_CALENDAR_ENABLED=true docker compose up --build`. Автоматизация в production по умолчанию выключена.
5. Тестовые письма видны в Mailpit по `http://localhost:8025`, консоль MinIO — `http://localhost:9001`.

Все опубликованные порты привязаны к `127.0.0.1`. При включённом seeding валидатор откажется запускаться с пустым, публичным примерным или слабым паролем, а также с одинаковыми admin/demo email или паролями. При изменении `SEED_ADMIN_PASSWORD`/`SEED_DEMO_PASSWORD` следующий запуск синхронизирует хэш уже существующей seed-учётки, поэтому так выполняется ротация. Секреты получает только одноразовый migrator-контейнер; при `SEED_ENABLED=false` их можно не задавать. Для shared-host контура также обязателен TLS.

Docker-контур всегда подключает web и admin к API и явно запрещает mock-режим. При прямом локальном `next dev` mock доступен автоматически; для проверки production-сборки без backend его нужно включить осознанно через `WEB_MOCK_MODE=true` и `ADMIN_MOCK_MODE=true`. В production отсутствие `INTERNAL_API_BASE_URL`/`ADMIN_API_URL` теперь завершается ошибкой загрузки, а не показом демонстрационных участников или mock-админки с автологином.

## Вход через Google

Создайте в Google Cloud OAuth 2.0 Client ID типа **Web application** и настройте consent screen. В список **Authorized redirect URIs** добавьте точный callback для нужной среды:

- локально: `http://localhost:8080/api/auth/google/callback`;
- production: `https://your-domain.example/api/auth/google/callback`.

Затем заполните `GOOGLE_CLIENT_ID` и `GOOGLE_CLIENT_SECRET` в `.env`. `APP_PUBLIC_URL` должен содержать публичный origin без завершающего `/`: локально `http://localhost:8080`, в production — реальный HTTPS-домен. Если обе Google-переменные пусты, вход через Google считается не настроенным. Client secret нельзя коммитить или передавать в `NEXT_PUBLIC_*`; для входа запрашиваются только базовые `openid`, `profile` и `email`, доступ к Gmail и Authorized JavaScript origins не нужен. Пока consent screen находится в режиме Testing, добавьте нужные Google-аккаунты в список test users.

Google OAuth требует единого публичного origin для web и API: браузер должен обращаться к API через same-origin `/api` (как в nginx gateway из `compose.yaml`). Не указывайте отдельный cross-origin API-домен в `NEXT_PUBLIC_API_BASE_URL`: callback, session cookie и финальный переход в `/portfolio` рассчитаны на общий origin. Для локального запуска на разных портах используйте reverse proxy, который публикует web и `/api` на одном origin.

Google-аккаунт определяется по стабильному идентификатору провайдера, а не связывается автоматически по email. Поскольку email обычной парольной регистрации пока не подтверждается, парольная и Google-учётка с одинаковым адресом остаются разными пользователями с разными кошельками; явное безопасное связывание аккаунтов — отдельная будущая функция.

Google-кнопка универсальна на страницах входа и регистрации: связанная Google-учётка входит в существующий аккаунт Qanta, а неизвестная создаёт новый. Страница-источник влияет только на возврат при ошибке. Поскольку первичное создание возможно с обеих страниц, перед Google-кнопкой в обоих режимах требуется подтверждение условий виртуального баланса; обычный парольный вход этим подтверждением не блокируется.

Production callback Google требует домен и TLS: обычный HTTP и raw IP допустимы только для localhost. Deploy workflow намеренно не загружает `.env`, поэтому production-значения нужно отдельно добавить в `/opt/prediction-market/.env`, после чего пересоздать API-контейнер. Перед ближайшим deploy также ротируйте `SEED_ADMIN_PASSWORD` и `SEED_DEMO_PASSWORD` в этом файле: workflow запускает тот же валидатор до миграций и перезапуска контейнеров и остановится при любом слабом или примерном секрете.

Для запуска без Docker используйте установленный .NET SDK из `global.json` и Node.js 20.9+; frontend-проекты объединены npm workspaces.

## Проверка

```sh
dotnet build src/backend/PredictionMarket.slnx
dotnet test src/backend/PredictionMarket.slnx --no-build
npm run lint
npm run typecheck
npm run build:frontends
docker compose --env-file .env.example config --quiet
docker compose --env-file .env.example --profile calendar-demo config --quiet
```

Экономическая модель и фактический HTTP/realtime-контракт описаны в `docs/adr/0001-trading-and-collateral.md` и `docs/api-contract.md`. Нормативная временная модель автоматических рынков находится в `docs/hourly-market-contract.md`, а обязательные инженерные правила для новых задач и ревью — в корневом `AGENTS.md`.

## Экономика запуска

- `1 VUSD = 10 000 atoms`; выигравший контракт погашается по `1 VUSD`.
- Допустимая цена контракта — ровно `0,01–0,99 VUSD` (`100..9900 atoms`).
- После первой успешной регистрации один раз начисляется `10 000 VUSD` (`100 000 000 atoms`).
- Максимальный номинал одной пользовательской заявки — `25 VUSD` (`250 000 atoms`).
- `MarketMaker:Enabled=false` по умолчанию; demo seeder и worker не создают системные котировки.

Стандартный `Seed:Enabled=true` создаёт только инфраструктуру запуска: treasury, системный collateral account, admin/demo users и категорию `crypto`. События и рынки создаёт hourly automation; Mars, sports и 30-дневные demo-рынки не seed-ятся. Для свежей БД treasury получает конфигурируемые `Seed:TreasuryBootstrapVusd=1000000`, а системный collateral account — `Seed:SystemCollateralBootstrapVusd=10000`. При `Seed:Enabled=false` seeder является строгим no-op; перед включением automation оператор должен отдельно создать эти системные записи и активного admin либо также отключить `HourlyAutomation:Enabled`.

## Защитные контуры

- Worker с первого цикла обслуживает hourly automation, общий lifecycle ручных рынков, проверку выключенного System MM и settlement. Due manual markets открываются/закрываются автоматически, а остатки заявок отменяются с освобождением резервов.
- `MarketMaker:Enabled=false` не означает «не проверять MM». При stale системной заявке order path сразу приостанавливает рынок; worker снимает активные заявки, включает kill switch/error state и создаёт critical incident. Admin API не позволяет включить per-market MM при выключенном runtime.
- Resolution preview подтверждает другой администратор. Выплата начинается не раньше чем через 5 минут после подтверждения. Полноценного пользовательского dispute workflow пока нет, поэтому это safety delay, а не завершённое окно оспаривания.
- Realtime использует durable outbox. После настраиваемого числа неудач poison message остаётся видимым dead letter с ошибкой, но не блокирует последующие события.
- Ручные lifecycle-операции и block/unblock требуют причины и сохраняют actor/before/after в admin audit. Полный WORM-аудит всех команд остаётся production-задачей.

## Границы MVP

VUSD — только виртуальный баланс без денежной стоимости: его нельзя купить, вывести, обменять или автоматически конвертировать в деньги или криптовалюту. В платформе нет платежей, KYC/AML, блокчейна, маржинальной торговли или юридических обещаний реальной биржи.

Текущая сборка не является production sign-off: до открытого пилота нужны dispute workflow, persisted global safe-stop при reconciliation drift, maker/checker для будущего System MM/увеличения риска и полный неизменяемый admin audit. Матрица ТЗ и UX-аудит находятся в `docs/qanta-v2.1-audit.md`, а экономические и API-решения — в `docs/adr/0001-trading-and-collateral.md` и `docs/api-contract.md`.
