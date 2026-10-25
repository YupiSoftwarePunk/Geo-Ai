#!/bin/sh
set -eu
invalid() { echo 'Invalid reverse-proxy configuration. Check the public hostname, ports, timeouts, and body limit.' >&2; exit 1; }
printf '%s' "$PUBLIC_HOST" | grep -Eq '^([a-zA-Z0-9]([a-zA-Z0-9-]*[a-zA-Z0-9])?\.)*[a-zA-Z0-9]([a-zA-Z0-9-]*[a-zA-Z0-9])?$' || invalid
printf '%s' "$PUBLIC_HTTPS_PORT" | grep -Eq '^[0-9]{1,5}$' || invalid
[ "$PUBLIC_HTTPS_PORT" -gt 0 ] && [ "$PUBLIC_HTTPS_PORT" -le 65535 ] || invalid
for value in "$CHAT_PROXY_READ_TIMEOUT" "$CHAT_PROXY_SEND_TIMEOUT"; do
    printf '%s' "$value" | grep -Eq '^[1-9][0-9]*(s|m)$' || invalid
done
printf '%s' "$MAX_REQUEST_BODY" | grep -Eq '^[1-9][0-9]*(k|m)$' || invalid
printf '%s' "$HSTS_MAX_AGE" | grep -Eq '^[0-9]+$' || invalid
printf '%s' "$BACKEND_ADDRESS" | grep -Eq '^[a-zA-Z0-9._-]+:[0-9]{1,5}$' || invalid
# Directory mounts make renewed symlinks/atomic replacements visible on reload.
test -r "/etc/nginx/tls/live/$PUBLIC_HOST/fullchain.pem" || { echo 'TLS certificate is missing. Complete certificate provisioning before starting Nginx.' >&2; exit 1; }
test -r "/etc/nginx/tls/live/$PUBLIC_HOST/privkey.pem" || { echo 'TLS private key is missing.' >&2; exit 1; }
