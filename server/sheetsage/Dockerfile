# SheetSage2 on a host of its own (service.py; ops/cloudflare/sheetsage, docs/RAILWAY.md "A song's second reading").
# The same environment, weights and checks as the worker image's NF_SHEETSAGE=1 layer (server/Dockerfile), so a
# reading made here is the one made there.  Build context: this folder.
FROM python:3.12-slim-bookworm

ENV PYTHONDONTWRITEBYTECODE=1 \
    PYTHONUNBUFFERED=1 \
    PIP_NO_CACHE_DIR=1 \
    PIP_DISABLE_PIP_VERSION_CHECK=1

# SheetSage2 opens the WAV it is handed with ffmpeg (service.py writes that WAV itself).
RUN apt-get update && apt-get install -y --no-install-recommends ffmpeg \
    && rm -rf /var/lib/apt/lists/*

COPY requirements.txt fetch.py files.sha256 /opt/sheetsage-recipe/
RUN python -m venv /opt/sheetsage \
    && /opt/sheetsage/bin/pip install --index-url https://download.pytorch.org/whl/cpu \
        torch==2.8.0 torchaudio==2.8.0 \
    && /opt/sheetsage/bin/pip install -r /opt/sheetsage-recipe/requirements.txt \
    && /opt/sheetsage/bin/python /opt/sheetsage-recipe/fetch.py \
    && (cd /app/models && sha256sum -c --quiet /opt/sheetsage-recipe/files.sha256)

COPY service.py /opt/sheetsage-service/service.py

RUN useradd --system --no-create-home sheetsage
USER sheetsage
# trust_remote_code copies the model's code into a cache the user can write.
ENV HF_HUB_OFFLINE=1 TRANSFORMERS_OFFLINE=1 HF_HOME=/tmp/hf PORT=8080
EXPOSE 8080
CMD ["/opt/sheetsage/bin/python", "-I", "/opt/sheetsage-service/service.py"]
