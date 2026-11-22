# Live ForexFactoryScrapper for compose service economic-calendar.
# Upstream Dockerfile copies files that no longer exist; this image clones the
# pinned API repo and lets forex-pytory fetch https://www.forexfactory.com/calendar.
FROM python:3.12-slim-bookworm

COPY requirements.lock /tmp/requirements.lock
ENV SCRAPPER_COMMIT=ef81efec22fcbc86a58a69c393a5743c2df221f6

RUN apt-get update \
    && apt-get install -y --no-install-recommends git ca-certificates \
    && git init /app && git -C /app fetch --depth 1 https://github.com/AtaCanYmc/ForexFactoryScrapper.git "$SCRAPPER_COMMIT" && git -C /app checkout --detach "$SCRAPPER_COMMIT" \
    && rm -rf /app/.git \
    && pip install --no-cache-dir --no-deps -r /tmp/requirements.lock && pip check \
    && apt-get purge -y git \
    && apt-get autoremove -y \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /app
ENV HOST=0.0.0.0 \
    PORT=5000 \
    DEBUG=false \
    PYTHONDONTWRITEBYTECODE=1 \
    PYTHONUNBUFFERED=1

USER 65534:65534
EXPOSE 5000
HEALTHCHECK --interval=10s --timeout=5s --start-period=20s --retries=10 \
    CMD python -c "import urllib.request; urllib.request.urlopen('http://127.0.0.1:5000/api/health', timeout=3)"

CMD ["python", "main.py"]
