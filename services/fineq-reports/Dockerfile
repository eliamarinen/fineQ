FROM python:3.12-slim

ENV PYTHONDONTWRITEBYTECODE=1 \
    PYTHONUNBUFFERED=1 \
    PIP_DISABLE_PIP_VERSION_CHECK=1

# Fixed uid/gid shared with the host's dedicated `fineqreports` user so the
# bind-mounted /srv/fineq-reports directory stays owned by that user.
RUN groupadd --gid 10001 fineqreports \
    && useradd --uid 10001 --gid 10001 --no-create-home \
       --shell /usr/sbin/nologin fineqreports

WORKDIR /app

COPY requirements.txt ./
RUN pip install --no-cache-dir -r requirements.txt

COPY pyproject.toml ./
COPY fineq_reports ./fineq_reports
RUN pip install --no-cache-dir --no-deps .

USER 10001:10001

EXPOSE 8787

HEALTHCHECK --interval=30s --timeout=3s --start-period=10s --retries=3 \
    CMD python -c "import urllib.request; urllib.request.urlopen('http://127.0.0.1:8787/health', timeout=2)"

ENTRYPOINT ["fineq-reports"]
CMD ["serve", "--host", "0.0.0.0", "--port", "8787"]
