#!/usr/bin/env bash
# Debian-based pinned Qdrant image has bash; no curl/package install required.
set -euo pipefail
exec 3<>/dev/tcp/127.0.0.1/6333
printf 'GET /readyz HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n' >&3
IFS= read -r -t 3 status <&3
[[ "$status" == HTTP/1.[01]' 200 '* ]]
