FROM ollama/ollama@sha256:2b8eecdb85aa6ea67c381c8ecffec04b2658496cf2821a8f88b0485bdff198e8 AS ollama
FROM qdrant/qdrant:v1.19.1@sha256:12364fe851b9f17356fc88189fc06d1b521262e04659ec7345975b00c9246a10 AS qdrant

FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:8af87eba5e7cdafb1514d7388be287365da97c132509e84dfe252ffd552398ca AS base
WORKDIR /app
ARG UBUNTU_SNAPSHOT=20261101T000000Z
RUN set -eu; \
    case "$(dpkg --print-architecture)" in amd64|i386) archive=ubuntu ;; *) archive=ubuntu-ports ;; esac; \
    snapshot_url="https://snapshot.ubuntu.com/$archive/$UBUNTU_SNAPSHOT/"; \
    for suite in noble noble-updates noble-security; do \
        printf 'deb [signed-by=/usr/share/keyrings/ubuntu-archive-keyring.gpg check-valid-until=no] %s %s main universe\n' \
            "$snapshot_url" "$suite"; \
    done > /tmp/ubuntu-snapshot.list; \
    set -- -o Dir::Etc::sourcelist=/tmp/ubuntu-snapshot.list -o Dir::Etc::sourceparts=-; \
    apt-get "$@" -o APT::Update::Error-Mode=any update; \
    apt-get "$@" install -y --no-install-recommends ca-certificates curl libopenblas0 libunwind8; \
    rm -rf /var/lib/apt/lists/*; \
    rm -f /tmp/ubuntu-snapshot.list /var/log/apt/history.log /var/log/apt/term.log /var/log/dpkg.log \
        /var/log/alternatives.log /var/cache/ldconfig/aux-cache
COPY --from=ollama /bin/ollama /usr/local/bin/ollama
COPY --from=ollama /usr/lib/ollama /usr/local/lib/ollama
COPY --from=qdrant /qdrant /qdrant
COPY --chmod=755 doc-reader/healthcheck.sh /usr/local/bin/doc-reader-healthcheck
RUN test -x /usr/local/lib/ollama/llama-server
RUN mkdir -p /app/documents /app/keys /var/lib/ollama/models /var/lib/qdrant/storage /qdrant/storage/audit /qdrant/snapshots/tmp \
    && chown -R $APP_UID:$APP_UID /app/documents /app/keys /var/lib/ollama /var/lib/qdrant /qdrant/storage /qdrant/snapshots \
    && chown $APP_UID:$APP_UID /qdrant \
    && chmod +x /qdrant/qdrant
RUN install -d -m 0750 -o "$APP_UID" -g "$APP_UID" /run/document-parser
ENV ASPNETCORE_HTTP_PORTS=8080 \
    DOCUMENT_ROOT=/app/documents \
    OLLAMA_HOST=127.0.0.1:11434 \
    OLLAMA_MODELS=/var/lib/ollama/models \
    OLLAMA_URL=http://127.0.0.1:11434 \
    OLLAMA_CONTEXT_LENGTH=4096 \
    OLLAMA_KEEP_ALIVE=-1m \
    OLLAMA_FLASH_ATTENTION=1 \
    NVIDIA_VISIBLE_DEVICES=all \
    NVIDIA_DRIVER_CAPABILITIES=compute,utility \
    LD_LIBRARY_PATH=/usr/local/nvidia/lib:/usr/local/nvidia/lib64 \
    START_LOCAL_SERVICES=true \
    QDRANT_HOST=127.0.0.1 \
    QDRANT_GRPC_PORT=6334 \
    QDRANT__SERVICE__HOST=127.0.0.1 \
    QDRANT__SERVICE__GRPC_PORT=6334 \
    QDRANT__STORAGE__STORAGE_PATH=/var/lib/qdrant/storage \
    RUST_BACKTRACE=1
EXPOSE 8080
HEALTHCHECK --interval=10s --timeout=8s --start-period=30m --retries=3 \
    CMD ["/usr/local/bin/doc-reader-healthcheck"]
USER $APP_UID

FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:747cbade5bfd918a175ac32f8f1d931edec2c7d0d5397a3de72eaef1ac1f66d2 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY ["doc-reader.Domain/doc-reader.Domain.csproj", "doc-reader.Domain/packages.lock.json", "doc-reader.Domain/"]
COPY ["doc-reader.Application/doc-reader.Application.csproj", "doc-reader.Application/packages.lock.json", "doc-reader.Application/"]
COPY ["doc-reader.Infrastructure/doc-reader.Infrastructure.csproj", "doc-reader.Infrastructure/packages.lock.json", "doc-reader.Infrastructure/"]
COPY ["doc-reader/doc-reader.csproj", "doc-reader/packages.lock.json", "doc-reader/"]
RUN dotnet restore "./doc-reader/doc-reader.csproj" --locked-mode --source https://api.nuget.org/v3/index.json
COPY . .
WORKDIR "/src/doc-reader"
RUN dotnet build "./doc-reader.csproj" --no-restore -c $BUILD_CONFIGURATION -o /app/build

FROM build AS publish
ARG BUILD_CONFIGURATION=Release
RUN dotnet publish "./doc-reader.csproj" --no-restore -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:8af87eba5e7cdafb1514d7388be287365da97c132509e84dfe252ffd552398ca AS document-parser
WORKDIR /app
RUN install -d -m 0750 -o "$APP_UID" -g "$APP_UID" /run/document-parser
COPY --from=publish /app/publish .
USER $APP_UID
ENTRYPOINT ["dotnet", "doc-reader.dll", "document-parser"]

FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .
ENTRYPOINT ["dotnet", "doc-reader.dll"]
