#!/usr/bin/env sh
set -eu

: "${ConnectionStrings__Postgres:?Set ConnectionStrings__Postgres to a disposable PostgreSQL test database}"
dotnet restore src/backend/PredictionMarket.slnx
dotnet build src/backend/PredictionMarket.slnx --no-restore --configuration Release
dotnet test src/backend/PredictionMarket.slnx --no-build --configuration Release
npm ci
npm run lint
npm run typecheck
npm test --workspace @prediction-market/web
npm test --workspace @prediction-market/admin
npm run build:frontends
npx playwright install chromium
npm run test:e2e --workspace @prediction-market/web
npm run test:e2e --workspace @prediction-market/admin
docker compose --env-file .env.example config --quiet
docker compose --profile checks --env-file .env.example config --quiet
bash -n scripts/deploy.sh
python3 -B -m unittest discover -s tests/deploy
git diff --check
