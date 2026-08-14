# Live ForexFactoryScrapper for compose service economic-calendar.
# Upstream Dockerfile copies files that no longer exist; this image clones the
# pinned API repo and lets forex-pytory fetch https://www.forexfactory.com/calendar.
FROM python:3.12-slim-bookworm

ARG SCRAPPER_REPO=https://github.com/AtaCanYmc/ForexFactoryScrapper.git
ARG SCRAPPER_REF=v2.0.0

RUN apt-get update \
    && apt-get install -y --no-install-recommends git ca-certificates \
    && git clone --depth 1 --branch "${SCRAPPER_REF}" "${SCRAPPER_REPO}" /app \
    && rm -rf /app/.git \
    && pip install --no-cache-dir -r /app/requirements.txt \
    && apt-get purge -y git \
    && apt-get autoremove -y \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /app
ENV HOST=0.0.0.0 \
    PORT=5000 \
    DEBUG=false \
    PYTHONDONTWRITEBYTECODE=1 \
    PYTHONUNBUFFERED=1

EXPOSE 5000
HEALTHCHECK --interval=10s --timeout=5s --start-period=20s --retries=10 \
    CMD python -c "import urllib.request; urllib.request.urlopen('http://127.0.0.1:5000/api/health', timeout=3)"

CMD ["python", "main.py"]
