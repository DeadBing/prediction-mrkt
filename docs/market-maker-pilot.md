# Технический пилот Market Maker

Объём согласован 9 сентября 2026: технические исправления и проверка на изолированной PostgreSQL, сначала на вручную выбранных рынках. `MARKET_MAKER_ENABLED` остаётся выключенным в локальном окружении; production в этой работе не меняется. Автовключение будущих событий или типов событий в этот этап не входит.

## Что изменено

- Планировщик использует разрешённые доменом границы `100..9900` atoms, включая крайние вероятности и несколько уровней.
- Замена котировок атомарна: transaction → shared platform safety gate → существующий market lock → order accounting → state/outbox → commit. Ошибка откатывает весь новый набор; отдельная транзакция отменяет прежние MM-заявки и сохраняет kill switch/error. Нового пространства advisory locks нет.
- Отключение конфигурации и kill switch ждут текущий refresh и отменяют только MM-заявки соответствующего аккаунта. Пользовательские заявки сохраняются. Остановка доступна при platform safe-stop; новые котировки требуют operational gate. Отключение всего runtime сохраняет существующую защиту: обнаруженный stale MM приостанавливает рынок и отменяет все оставшиеся заявки.
- Прямые MM BUY/SELL видны в стакане. В синтетическую цену противоположного исхода попадает только `participantQuantity`: MM BUY не является контрагентом для participant complete-set mint. API, web mapper, realtime, mocks и UI используют один контракт.
- Админка получает реальные heartbeat, ошибку, активные котировки, инвентарь и сумму BUY-резервов конкретного рынка. Включённый checkbox или HTTP 200 не выдаются за подтверждение работающего MM. Polling не затирает несохранённую форму; сохранение/остановка перечитывают серверное состояние.
- Worker выбирает отсутствующее/самое старое refresh state, чтобы обновлять все выбранные рынки при ограниченном размере пакета.

## Тестовый сценарий

`PostgresTradingRaceTests.MarketMaker.cs` использует существующий disposable database fixture и настоящий Npgsql. Runtime MM включён только в конфигурации теста.

Основной сценарий создаёт обеспеченный complete-set inventory, публикует 12 MM-котировок, исполняет BUY и обратный SELL участника, проверяет idempotent replay и частичные исполнения, обновляет котировки из нового DbContext, закрывает торговлю на cutoff, дожидается challenge window и проводит settlement. В конце проверяются отсутствие резервов/позиций, повторный settlement, сохранение общего количества atoms, баланс журналов и collateral reconciliation.

Отдельные сценарии проверяют остановку и kill switch во время refresh с независимыми connections, rollback после частично сформированного набора, совместную работу refresh/participant order/safety reconciliation, отсутствие голодания пакетов и восстановление отсутствующего legacy state. Контрактные API-тесты проверяют quantity для смешанного стакана и persisted monitor; frontend-тесты проверяют implied quantities и статусы MM. Admin test runner включён в CI.

Команда для отдельного локального PostgreSQL на порту `55432` (не для общей БД):

```powershell
$env:ConnectionStrings__Postgres='Host=127.0.0.1;Port=55432;Database=prediction_market_tests;Username=postgres;Password=postgres'
dotnet test src/backend/PredictionMarket.slnx --no-build --configuration Release
```

Без `ConnectionStrings__Postgres` существующий fixture возвращается раньше PostgreSQL-проверок; такой запуск не подтверждает пилот. Полный backend-прогон 9 сентября: 1261 passed, один штатный skip внешнего `LiveEconomicCalendarEndToEndTests`. Restore и Release build завершились с кодом 0; NuGet сообщил `NU1900` о недоступности индекса проверки уязвимостей.

Frontend и остальные обязательные проверки завершились с кодом 0: `npm ci`, `npm run lint`, `npm run typecheck`, web/admin tests, `npm run build:frontends`, `docker compose --env-file .env.example config --quiet`, `git diff --check`. Lint оставляет одно предупреждение о ref в cleanup MM polling; admin test runner сообщает о выводе типа ES module. Неизменённый npm lock-файл при `npm ci` сообщил о трёх уязвимостях зависимостей (2 high, 1 critical). Браузерный прогон и production-развёртывание не выполнялись.

## Ограничения и развёртывание

Это техническая готовность выбранного сценария, а не разрешение включить System MM в production. По ADR 0001 отдельно нужны согласованный риск-капитал и подтверждение другим администратором. Эти механизмы здесь не реализованы. `MaxCashBudgetAtoms` ограничивает BUY-резервы, не совокупный убыток; кошелёк может использоваться несколькими рынками. Автоматически созданные рынки с нулевым inventory не получают SELL-котировки только от включения флага.

Изменений схемы и миграций нет. При развёртывании сохранять `MarketMaker:Enabled=false` у API и Worker, пока оба сервиса и web/admin не обновлены: старый Worker не знает нового протокола атомарного refresh. Отсутствующее `participantQuantity` новый web трактует как ноль. При откате к старым бинарникам MM также должен оставаться выключенным. Тестовый флаг нельзя переносить в production `.env`.
