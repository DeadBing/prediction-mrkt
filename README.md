# Пульс — prediction market MVP

«Пульс» — локальная demo-платформа рынков прогнозов с виртуальными кредитами, N-исходными рынками, CLOB, системной ликвидностью, портфелем, рейтингом прогнозистов и отдельной админкой.

График вероятности строится из собственных исполненных сделок: API агрегирует immutable fills в OHLC-интервалы для диапазонов от часа до всей истории, а frontend обновляет ряд через realtime. Внешний платный поставщик для этого не нужен.

Фишка MVP — автоматически создаваемые часовые рынки BTC/ETH: четыре будущих UTC-окна поддерживаются worker-процессом, а исход фиксируется по точной часовой свече. В локальном режиме источник детерминированный (`Mock`), Coinbase включается настройкой окружения.

## Стек

- .NET 10 / ASP.NET Core / EF Core / Npgsql
- Next.js 16 / React 19 / TypeScript
- PostgreSQL 18, MinIO, Mailpit
- Docker Compose и nginx gateway

## Локальный запуск

1. Скопируйте `.env.example` в `.env` и при необходимости смените demo-пароли.
2. Выполните `docker compose up --build`.
3. Откройте `http://localhost:8080`; админка доступна по `http://localhost:8080/admin`.
4. Тестовые письма видны в Mailpit по `http://localhost:8025`, консоль MinIO — `http://localhost:9001`.

Все опубликованные порты привязаны к `127.0.0.1`. Значения из `.env.example`, включая `admin@forecast.local` / `ChangeMe123!`, предназначены только для локального demo; перед любым shared-host запуском замените пароли и добавьте TLS.

Для запуска без Docker используйте установленный .NET SDK из `global.json` и Node.js 20.9+; frontend-проекты объединены npm workspaces.

## Проверка

```sh
dotnet build src/backend/PredictionMarket.slnx
dotnet test src/backend/PredictionMarket.slnx --no-build
npm run lint
npm run typecheck
npm run build:frontends
docker compose --env-file .env.example config --quiet
```

Экономическая модель и фактический HTTP/realtime-контракт описаны в `docs/adr/0001-trading-and-collateral.md` и `docs/api-contract.md`.

## Границы MVP

Платформа использует только виртуальные кредиты. В ней нет платежей, вывода средств, KYC/AML, блокчейна, маржинальной торговли или юридических обещаний реальной биржи. Полные продуктовые и экономические решения зафиксированы в `docs/adr`.
