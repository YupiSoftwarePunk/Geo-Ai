FROM ollama/ollama:latest AS ollama
FROM qdrant/qdrant:v1.19.1 AS qdrant

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
WORKDIR /app
RUN apt-get update \
    && apt-get install -y --no-install-recommends ca-certificates curl libopenblas0 libunwind8 libvulkan1 \
    && rm -rf /var/lib/apt/lists/*
COPY --from=ollama /bin/ollama /usr/local/bin/ollama
COPY --from=ollama /usr/lib/ollama /usr/local/lib/ollama
COPY --from=qdrant /qdrant /qdrant
RUN test -x /usr/local/lib/ollama/llama-server
RUN mkdir -p /app/documents /app/keys /var/lib/ollama/models /var/lib/qdrant/storage /qdrant/storage/audit /qdrant/snapshots/tmp \
    && chown -R $APP_UID:$APP_UID /app/documents /app/keys /var/lib/ollama /var/lib/qdrant /qdrant/storage /qdrant/snapshots \
    && chown $APP_UID:$APP_UID /qdrant \
    && chmod +x /qdrant/qdrant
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
USER $APP_UID

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY ["doc-reader/doc-reader.csproj", "doc-reader/"]
RUN dotnet restore "./doc-reader/doc-reader.csproj"
COPY . .
WORKDIR "/src/doc-reader"
RUN dotnet build "./doc-reader.csproj" -c $BUILD_CONFIGURATION -o /app/build

FROM build AS publish
ARG BUILD_CONFIGURATION=Release
RUN dotnet publish "./doc-reader.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .
ENTRYPOINT ["dotnet", "doc-reader.dll"]
