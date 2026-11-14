"""Exercise the checked-in ingress route expression in an isolated nginx container."""
from pathlib import Path
import re
import subprocess

root = Path(__file__).resolve().parents[1]
template = (root / "ds-client/nginx/default.conf.template").read_text(encoding="utf-8")
matches = re.findall(r"^\s*location ~ (\^/backend/[^\s]+) \{$", template, re.MULTILINE)
if len(matches) != 1:
    raise SystemExit("Expected exactly one backend ingress expression.")

config = """events {} http {
  upstream backend { server 127.0.0.1:8081; }
  server { listen 8081; location / { return 200 "backend:$uri"; } }
  server { listen 8080;
    location ~ %s { rewrite ^/backend(/.*)$ $1 break; proxy_pass http://backend; }
    location /backend { return 404; }
  }
}
""" % matches[0]

shell = r'''cat > /tmp/test-nginx.conf
nginx -t -c /tmp/test-nginx.conf || exit 1
nginx -c /tmp/test-nginx.conf || exit 1
for path in /api/agents /api/agent-chats/123/messages /api/documents/123/download /api/jobs /api/admin/settings /api/auth/me /query; do
  value="$(wget -qO- "http://127.0.0.1:8080/backend$path")" || exit 1
  [ "$value" = "backend:$path" ] || exit 1
done
for path in /api/agents-evil /api/admin/unknown /health /api/unknown /openapi/v1.json; do
  if wget -qO- "http://127.0.0.1:8080/backend$path" >/dev/null 2>&1; then exit 1; fi
done
echo 'PASS: allowed routes proxy and non-allowlisted routes are denied'
'''

subprocess.run([
    "docker", "run", "--rm", "-i", "--network", "none",
    "nginx:stable-alpine@sha256:c59d1f8b1e0e42da75be973424cd72e23f7f8adfb54e982f4d1cd0216a5a5576",
    "sh", "-c", shell,
], input=config, text=True, check=True)
