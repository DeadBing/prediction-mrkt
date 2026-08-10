#!/usr/bin/env sh
set -eu

dotnet build src/backend/PredictionMarket.slnx
dotnet test src/backend/PredictionMarket.slnx --no-build
npm run lint
npm run typecheck
npm run build:frontends
docker compose --env-file .env.example config --quiet
