#!/usr/bin/env bash
set -euo pipefail

# Read-only probe from the app network. It never prints the bearer key or vectors.
# Run from the repository root on the target host after the TEI profile is healthy.
env_file=${1:?Usage: bash scripts/verify-tei-backend.sh /absolute/path/to/server.env}
[[ "$env_file" = /* && -f "$env_file" ]] || { echo 'Expected an existing absolute env-file path.' >&2; exit 2; }

docker compose --env-file "$env_file" -f compose.yaml -f deploy/compose.vllm.yaml -f deploy/compose.embedding.yaml \
  exec -T app sh -ec '
    test "$EMBEDDING_PROVIDER" = openai
    test "$EMBEDDING_BASE_URL" = http://embedding:8080/v1/
    test "$EMBEDDING_MODEL" = geo-ai-embedding
    test "$EMBEDDING_DIMENSIONS" = 1024
    test "$EMBEDDING_BATCH_SIZE" = 4
    test -r "$EMBEDDING_API_KEY_FILE"
    key=$(cat "$EMBEDDING_API_KEY_FILE")
    case "$key" in ""|*[!A-Za-z0-9._~+/=-]*) exit 2 ;; esac
    printf "header = \"Authorization: Bearer %s\"\n" "$key" |
      curl --fail --silent --show-error --max-time 180 --config - \
        -H "Content-Type: application/json" \
        --data-binary "{\"model\":\"geo-ai-embedding\",\"input\":[\"Плотность горной породы.\",\"Плотность горной породы.\"]}" \
        http://embedding:8080/v1/embeddings
  ' | python3 -c '
import json, math, sys
try:
    response = json.load(sys.stdin)
    data = response["data"]
    if response.get("model") != "geo-ai-embedding" or len(data) != 2:
        raise ValueError()
    vectors = {row["index"]: row["embedding"] for row in data}
    if set(vectors) != {0, 1}:
        raise ValueError()
    for vector in vectors.values():
        if len(vector) != 1024 or not all(isinstance(v, (int, float)) and math.isfinite(v) for v in vector):
            raise ValueError()
        if abs(math.sqrt(sum(v*v for v in vector)) - 1.0) > 0.001:
            raise ValueError()
    if max(abs(a-b) for a,b in zip(vectors[0], vectors[1])) > 0.0001:
        raise ValueError()
except (ValueError, TypeError, KeyError, IndexError):
    print("FAIL: invalid TEI embedding response", file=sys.stderr)
    sys.exit(1)
print("PASS: backend network, TEI gateway, two finite normalized 1024-dimensional vectors")
'
