FROM python:3.13-alpine
WORKDIR /opt/trading-pilot
COPY pilot_client.py pilot_strategy.py run.py check_start.py ./
RUN mkdir -p /pilot/state /pilot/report && chown 65532:65532 /pilot/state /pilot/report && chmod 700 /pilot/state
USER 65532:65532
ENV PYTHONDONTWRITEBYTECODE=1 PYTHONUNBUFFERED=1
ENTRYPOINT ["python", "run.py"]
