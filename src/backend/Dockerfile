# syntax=docker/dockerfile:1.7
FROM mcr.microsoft.com/dotnet/sdk:10.0.404 AS build
WORKDIR /workspace

COPY global.json Directory.Build.props ./
COPY src/backend/PredictionMarket.Domain/PredictionMarket.Domain.csproj src/backend/PredictionMarket.Domain/
COPY src/backend/PredictionMarket.Application/PredictionMarket.Application.csproj src/backend/PredictionMarket.Application/
COPY src/backend/PredictionMarket.Infrastructure/PredictionMarket.Infrastructure.csproj src/backend/PredictionMarket.Infrastructure/
COPY src/backend/PredictionMarket.Api/PredictionMarket.Api.csproj src/backend/PredictionMarket.Api/
COPY src/backend/PredictionMarket.Worker/PredictionMarket.Worker.csproj src/backend/PredictionMarket.Worker/
RUN dotnet restore src/backend/PredictionMarket.Api/PredictionMarket.Api.csproj \
    && dotnet restore src/backend/PredictionMarket.Worker/PredictionMarket.Worker.csproj

COPY src/backend/ src/backend/
RUN dotnet publish src/backend/PredictionMarket.Api/PredictionMarket.Api.csproj -c Release --no-restore -o /out/api \
    && dotnet publish src/backend/PredictionMarket.Worker/PredictionMarket.Worker.csproj -c Release --no-restore -o /out/worker

FROM mcr.microsoft.com/dotnet/aspnet:10.0.15 AS api-runtime
WORKDIR /app
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*
COPY --from=build /out/api/ .
ENV ASPNETCORE_URLS=http://+:8080
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "PredictionMarket.Api.dll"]

FROM mcr.microsoft.com/dotnet/runtime:10.0.15 AS worker-runtime
WORKDIR /app
COPY --from=build /out/worker/ .
USER $APP_UID
ENTRYPOINT ["dotnet", "PredictionMarket.Worker.dll"]
