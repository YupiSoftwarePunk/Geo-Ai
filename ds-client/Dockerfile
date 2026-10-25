FROM node:24-alpine@sha256:06d7adf3e0ef61a13f1d28682726366f97a15aa1888c934d3ecec86c33918b53 AS build
WORKDIR /app

COPY package.json package-lock.json ./
RUN npm ci --include=dev --include=optional

COPY . .
ENV VITE_API_BASE_URL=/backend
RUN npm run build

FROM nginx:stable-alpine@sha256:c59d1f8b1e0e42da75be973424cd72e23f7f8adfb54e982f4d1cd0216a5a5576 AS runtime
ENV BACKEND_ADDRESS=app:8080 \
    PUBLIC_HOST=localhost \
    PUBLIC_HTTPS_PORT=3443 \
    CHAT_PROXY_READ_TIMEOUT=600s \
    CHAT_PROXY_SEND_TIMEOUT=600s \
    MAX_REQUEST_BODY=16m \
    HSTS_MAX_AGE=0 \
    NGINX_ENVSUBST_FILTER="^(BACKEND_ADDRESS|PUBLIC_HOST|PUBLIC_HTTPS_PORT|CHAT_PROXY_READ_TIMEOUT|CHAT_PROXY_SEND_TIMEOUT|MAX_REQUEST_BODY|HSTS_MAX_AGE)$"
COPY --chmod=755 nginx/10-validate-settings.sh /docker-entrypoint.d/10-validate-settings.sh
COPY nginx/default.conf.template /etc/nginx/templates/default.conf.template
COPY nginx/backend-proxy.conf.template /etc/nginx/templates/snippets/backend-proxy.conf.template
COPY --from=build /app/dist /usr/share/nginx/html

EXPOSE 80 443
HEALTHCHECK --interval=30s --timeout=3s --start-period=5s --retries=3 \
    CMD wget -q -O /dev/null http://127.0.0.1:8081/healthz || exit 1
