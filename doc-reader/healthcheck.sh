#!/bin/sh
set -eu

# Check HTTP readiness without running inference or changing the document index.
curl --fail --silent --show-error --max-time 2 http://127.0.0.1:8080/ > /dev/null
curl --fail --silent --show-error --max-time 2 "${OLLAMA_URL:-http://127.0.0.1:11434}/api/tags" > /dev/null
curl --fail --silent --show-error --max-time 2 "http://${QDRANT_HOST:-127.0.0.1}:${QDRANT_HTTP_PORT:-6333}/healthz" > /dev/null
