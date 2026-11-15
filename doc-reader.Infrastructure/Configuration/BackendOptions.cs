using doc_reader.Application.Options;
using System.Globalization;
using System.Text.RegularExpressions;

namespace doc_reader.Infrastructure.Configuration;

public sealed record ServiceEndpoints(Uri Ollama, string QdrantHost, int QdrantHttpPort, int QdrantGrpcPort)
{
    public Uri OllamaHealth => new(Ollama, "api/tags");
    public Uri QdrantHealth => new UriBuilder("http", QdrantHost, QdrantHttpPort, "healthz").Uri;

    public static ServiceEndpoints Read(IConfiguration configuration)
    {
        var url = configuration["OLLAMA_URL"] ?? "http://localhost:11434";
        if (!Uri.TryCreate(url.TrimEnd('/') + "/", UriKind.Absolute, out var ollama) ||
            (ollama.Scheme != "http" && ollama.Scheme != "https") ||
            ollama.UserInfo.Length > 0 || ollama.Query.Length > 0 || ollama.Fragment.Length > 0)
            throw ConfigurationValue.Error("OLLAMA_URL", "must be an absolute HTTP(S) URL without credentials, query or fragment");
        var host = configuration["QDRANT_HOST"] ?? "localhost";
        InferenceEndpointPolicy.Validate(ollama, "OLLAMA_URL");
        if (Uri.CheckHostName(host) == UriHostNameType.Unknown)
            throw ConfigurationValue.Error("QDRANT_HOST", "must be a hostname or IP address without a scheme or path");
        return new(ollama, host,
            ConfigurationValue.Integer(configuration, "QDRANT_HTTP_PORT", 6333, 1, 65535),
            ConfigurationValue.Integer(configuration, "QDRANT_GRPC_PORT", 6334, 1, 65535));
    }
}

public sealed record ModelOptions(string ChatModel, string EmbeddingModel, int ContextLength, string KeepAlive, int GpuLayers, TimeSpan RequestTimeout)
{
    public bool? Think { get; init; }
    public int NumParallel { get; init; } = 4;
    public int MaxQueue { get; init; } = 64;
    public int Workers { get; init; } = 1;
    public int MaxOutputTokens { get; init; } = 512;
    public int ContextOverheadTokens { get; init; } = 256;
}
public sealed record VectorOptions(string Collection, int Dimensions);
public sealed record RagOptions(int ChunkSize, int Overlap, int EmbeddingBatchSize, int SearchLimit, int HistoryMessages)
{
    public float? MinScore { get; init; }
    public int? ContextBudgetTokens { get; init; }
    public string SearchMode { get; init; } = "semantic";
    public string Reranker { get; init; } = "none";
    public bool VerifyEvidenceRelevance { get; init; }
}

public sealed record StorageOptions(string DocumentRoot, string KeyPath)
{
    public void Prepare()
    {
        PrepareDirectory(DocumentRoot, "DOCUMENT_ROOT", writable: false);
        PrepareDirectory(KeyPath, "DataProtection__KeyPath", writable: true);
    }

    private static void PrepareDirectory(string path, string key, bool writable)
    {
        try
        {
            Directory.CreateDirectory(path);
            if (writable)
            {
                using var probe = new FileStream(Path.Combine(path, $".write-probe-{Guid.NewGuid():N}"),
                    FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            else
            {
                using var entries = Directory.EnumerateFileSystemEntries(path).GetEnumerator();
                entries.MoveNext();
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            throw ConfigurationValue.Error(key, writable ? "must identify a writable directory" : "must identify a readable directory (or a location where it can be created)");
        }
    }
}

public sealed record BackendOptions(ServiceEndpoints Endpoints, ModelOptions Model, VectorOptions Vector, RagOptions Rag,
    StorageOptions Storage, bool StartLocalServices, bool RequireHttps)
{
    public InferenceOptions Inference { get; init; } = InferenceOptions.Native;
    public EmbeddingOptions Embedding { get; init; } = EmbeddingOptions.Native;
    public DocumentExtractionOptions Extraction { get; init; } = new();
    public InferenceRequestLimits InferenceRequests { get; init; } = InferenceRequestLimits.Default;
    public TimeSpan DocumentWorkerPollInterval { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan? QueueWorkerHeartbeatTimeout { get; init; }
    // Empty disables automatic pruning; no archive retention value is assumed by default.
    public int? DocumentVersionRetentionCount { get; init; }
    // Disabled unless an operator explicitly configures a positive retry bound.
    public int? DocumentJobAutoRetryLimit { get; init; }
    public PaginationOptions Pagination { get; init; } = PaginationOptions.Default;
    public IReadOnlyList<Uri> OllamaWorkerEndpoints => Enumerable.Range(0, Model.Workers)
        .Select(index => new UriBuilder(Endpoints.Ollama) { Port = Endpoints.Ollama.Port + index }.Uri).ToArray();
    public SessionLifetimeOptions Sessions { get; init; } = SessionLifetimeOptions.Default;
    public LoginProtectionOptions LoginProtection { get; init; } = LoginProtectionOptions.Default;

    public static BackendOptions Read(IConfiguration configuration, string contentRoot)
    {
        var inference = InferenceOptions.Read(configuration);
        var embeddingOptions = EmbeddingOptions.Read(configuration);
        if (inference.Provider == InferenceProvider.OpenAi &&
            (string.IsNullOrWhiteSpace(configuration["INFERENCE_MODEL"]) || configuration["INFERENCE_CONTEXT_LENGTH"] is null))
            throw ConfigurationValue.Error("INFERENCE_MODEL/INFERENCE_CONTEXT_LENGTH", "must be explicitly configured for openai");
        var endpoints = ServiceEndpoints.Read(configuration);
        var model = ConfigurationValue.Name(configuration, "OLLAMA_MODEL", "qwen3.5:4b", @"\A[a-zA-Z0-9][a-zA-Z0-9._:/-]*\z");
        var embedding = embeddingOptions.OpenAi
            ? ConfigurationValue.Name(configuration, "EMBEDDING_MODEL", "", @"\A[a-zA-Z0-9][a-zA-Z0-9._:/-]*\z")
            : ConfigurationValue.Name(configuration, "OLLAMA_EMBEDDING_MODEL", "nomic-embed-text", @"\A[a-zA-Z0-9][a-zA-Z0-9._:/-]*\z");
        var keepAlive = configuration["OLLAMA_KEEP_ALIVE"] ?? "-1m";
        if (!Regex.IsMatch(keepAlive, @"\A(?:0|-1|-?(?:[0-9]+(?:\.[0-9]+)?(?:ns|us|ms|s|m|h))+)\z"))
            throw ConfigurationValue.Error("OLLAMA_KEEP_ALIVE", "must be a duration such as 30m, 0 to unload, or -1m to retain the model");
        var timeoutKey = inference.Provider == InferenceProvider.OpenAi ? "INFERENCE_REQUEST_TIMEOUT_SECONDS" : "OLLAMA_REQUEST_TIMEOUT_SECONDS";
        if (inference.Provider == InferenceProvider.OpenAi && configuration[timeoutKey] is null or "infinite")
            throw ConfigurationValue.Error(timeoutKey, "must be explicitly configured as finite positive seconds for openai");
        var timeout = configuration[timeoutKey] is null or "infinite"
            ? Timeout.InfiniteTimeSpan
            : TimeSpan.FromSeconds(ConfigurationValue.Integer(configuration, timeoutKey, 0, 1, int.MaxValue / 1000));
        var chunkSize = ConfigurationValue.Integer(configuration, "RAG_CHUNK_SIZE", 500, 1);
        var overlap = ConfigurationValue.Integer(configuration, "RAG_CHUNK_OVERLAP", 50, 0);
        var embeddingBatchSize = ConfigurationValue.Integer(configuration, "EMBEDDING_BATCH_SIZE", embeddingOptions.OpenAi && embeddingOptions.BaseUrl?.Host == "embedding" ? 4 : 24, 1);
        if (embeddingOptions.OpenAi && embeddingOptions.BaseUrl?.Host == "embedding" && embeddingBatchSize > 4)
            throw ConfigurationValue.Error("EMBEDDING_BATCH_SIZE", "must not exceed 4 for the configured embedding gateway");
        if (overlap >= chunkSize)
            throw ConfigurationValue.Error("RAG_CHUNK_OVERLAP", "must be less than RAG_CHUNK_SIZE");
        var startLocal = ConfigurationValue.Boolean(configuration, "START_LOCAL_SERVICES", false);
        var workers = string.IsNullOrWhiteSpace(configuration["OLLAMA_WORKERS"])
            ? startLocal && model.StartsWith("qwen3.5:", StringComparison.OrdinalIgnoreCase) ? 2 : 1
            : ConfigurationValue.Integer(configuration, "OLLAMA_WORKERS", 1, 1, 16);
        if (workers > 1 && (!startLocal || endpoints.Ollama.Port + workers - 1 > 65535))
            throw ConfigurationValue.Error("OLLAMA_WORKERS", "requires managed local services and available consecutive loopback ports");
        if (startLocal && inference.Provider == InferenceProvider.OpenAi)
            throw ConfigurationValue.Error("START_LOCAL_SERVICES", "must be false for an externally managed OpenAI-compatible runtime");
        // The bundled supervisor starts services in this container, not on a remote host.
        if (startLocal && (!endpoints.Ollama.IsLoopback || endpoints.Ollama.Scheme != "http" || endpoints.Ollama.AbsolutePath != "/" ||
            !(endpoints.QdrantHost.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
              System.Net.IPAddress.TryParse(endpoints.QdrantHost.Trim('[', ']'), out var address) && System.Net.IPAddress.IsLoopback(address))))
            throw ConfigurationValue.Error("START_LOCAL_SERVICES", "requires loopback OLLAMA_URL (HTTP, no path prefix) and QDRANT_HOST; disable it for external services");
        return new(endpoints,
            new(inference.Provider == InferenceProvider.OpenAi ? ConfigurationValue.Name(configuration, "INFERENCE_MODEL", "", @"\A[a-zA-Z0-9][a-zA-Z0-9._:/-]*\z") : model,
                embedding, ConfigurationValue.Integer(configuration, inference.Provider == InferenceProvider.OpenAi ? "INFERENCE_CONTEXT_LENGTH" : "OLLAMA_CONTEXT_LENGTH", 4096, 1), keepAlive,
                ConfigurationValue.Integer(configuration, "OLLAMA_GPU_LAYERS", 999, 0), timeout)
            {
                // Qwen3.5 separates thinking from answer text. Use direct
                // answers by default; deployments can explicitly opt back in.
                Think = string.IsNullOrWhiteSpace(configuration["OLLAMA_THINK"])
                    ? model.StartsWith("qwen3.5:", StringComparison.OrdinalIgnoreCase) ? false : null
                    : ConfigurationValue.Boolean(configuration, "OLLAMA_THINK", false),
                NumParallel = ConfigurationValue.Integer(configuration, "OLLAMA_NUM_PARALLEL", 4, 1),
                MaxQueue = ConfigurationValue.Integer(configuration, "OLLAMA_MAX_QUEUE", 64, 1),
                Workers = workers,
                MaxOutputTokens = ConfigurationValue.Integer(configuration, "INFERENCE_MAX_OUTPUT_TOKENS", 512, 1),
                ContextOverheadTokens = ConfigurationValue.Integer(configuration, "INFERENCE_CONTEXT_OVERHEAD_TOKENS", 256, 0)
            },

            new(ConfigurationValue.Name(configuration, "QDRANT_COLLECTION", "documents", @"\A[a-zA-Z0-9_.-]+\z"),
                ConfigurationValue.Integer(configuration, "EMBEDDING_DIMENSIONS", 768, 1)),
            new(chunkSize, overlap, embeddingBatchSize,
                ConfigurationValue.Integer(configuration, "RAG_SEARCH_LIMIT", 5, 1), ConfigurationValue.Integer(configuration, "CHAT_HISTORY_MESSAGES", 12, 1))
            {
                MinScore = ConfigurationValue.OptionalCosineScore(configuration, "RAG_SEARCH_MIN_SCORE"),
                ContextBudgetTokens = ConfigurationValue.OptionalPositiveInteger(configuration, "RAG_CONTEXT_BUDGET_TOKENS"),
                SearchMode = ConfigurationValue.Choice(configuration, "RAG_SEARCH_MODE", "semantic", ["semantic", "fulltext", "hybrid"]),
                Reranker = ConfigurationValue.Choice(configuration, "RAG_RERANKER", "none", ["none", "lexical"]),
                VerifyEvidenceRelevance = ConfigurationValue.Boolean(configuration, "RAG_VERIFY_EVIDENCE_RELEVANCE", false)
            },
            new(ConfigurationValue.DirectoryPath(configuration, "DOCUMENT_ROOT", Path.Combine(AppContext.BaseDirectory, "documents"), contentRoot),
                ConfigurationValue.DirectoryPath(configuration, "DataProtection:KeyPath", Path.Combine(contentRoot, ".keys"), contentRoot)),
            startLocal, ConfigurationValue.Boolean(configuration, "AUTH_REQUIRE_HTTPS", false))
        {
            Inference = inference,
            Embedding = embeddingOptions,
            Extraction = DocumentExtractionOptions.Read(configuration),
            InferenceRequests = InferenceRequestLimits.Read(configuration),
            DocumentWorkerPollInterval = TimeSpan.FromSeconds(ConfigurationValue.Integer(configuration, "DOCUMENT_WORKER_POLL_SECONDS", 1, 1, int.MaxValue / 1000)),
            QueueWorkerHeartbeatTimeout = ConfigurationValue.OptionalPositiveInteger(configuration, "QUEUE_WORKER_HEARTBEAT_TIMEOUT_SECONDS") is int heartbeat ? TimeSpan.FromSeconds(heartbeat) : null,
            DocumentVersionRetentionCount = ConfigurationValue.OptionalPositiveInteger(configuration, "DOCUMENT_VERSION_RETENTION_COUNT"),
            DocumentJobAutoRetryLimit = ConfigurationValue.OptionalPositiveInteger(configuration, "DOCUMENT_JOB_AUTO_RETRY_LIMIT"),
            Pagination = PaginationConfiguration.Read(configuration),
            Sessions = new(TimeSpan.FromSeconds(ConfigurationValue.Integer(configuration, "AUTH_SESSION_LIFETIME_SECONDS",
                (int)SessionLifetimeOptions.Default.Lifetime.TotalSeconds, 1))),
            LoginProtection = new(
                ConfigurationValue.Integer(configuration, "AUTH_MAX_FAILED_ATTEMPTS", LoginProtectionOptions.Default.MaxFailedAttempts, 1),
                TimeSpan.FromSeconds(ConfigurationValue.Integer(configuration, "AUTH_LOCKOUT_SECONDS", (int)LoginProtectionOptions.Default.LockoutDuration.TotalSeconds, 1)),
                ConfigurationValue.Integer(configuration, "AUTH_LOGIN_RATE_LIMIT", LoginProtectionOptions.Default.RatePermitLimit, 1),
                TimeSpan.FromSeconds(ConfigurationValue.Integer(configuration, "AUTH_LOGIN_RATE_WINDOW_SECONDS", (int)LoginProtectionOptions.Default.RateWindow.TotalSeconds, 1, int.MaxValue / 1000)))
        };
    }
}

internal static class ConfigurationValue
{
    internal static ApplicationConfigurationException Error(string key, string requirement) => new($"{key.Replace(":", "__")} {requirement}. Configuration value omitted.");

    internal static int Integer(IConfiguration configuration, string key, int fallback, int min, int max = int.MaxValue)
    {
        if (configuration[key] is not { } text) return fallback;
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value < min || value > max)
            throw Error(key, $"must be an integer between {min} and {max}");
        return value;
    }

    internal static float? OptionalCosineScore(IConfiguration configuration, string key)
    {
        if (string.IsNullOrWhiteSpace(configuration[key])) return null;
        if (!float.TryParse(configuration[key], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ||
            !float.IsFinite(value) || value < -1 || value > 1)
            throw Error(key, "must be a finite cosine score between -1 and 1, or empty to disable");
        return value;
    }

    internal static int? OptionalPositiveInteger(IConfiguration configuration, string key)
    {
        if (string.IsNullOrWhiteSpace(configuration[key])) return null;
        return Integer(configuration, key, 0, 1);
    }

    internal static string Choice(IConfiguration configuration, string key, string fallback, string[] choices)
    {
        var value = configuration[key] ?? fallback;
        if (!choices.Contains(value, StringComparer.Ordinal)) throw Error(key, "has an unsupported value");
        return value;
    }

    internal static bool Boolean(IConfiguration configuration, string key, bool fallback)
    {
        if (configuration[key] is not { } text) return fallback;
        if (!bool.TryParse(text, out var value)) throw Error(key, "must be true or false");
        return value;
    }

    internal static string Name(IConfiguration configuration, string key, string fallback, string pattern)
    {
        var value = configuration[key] ?? fallback;
        if (!Regex.IsMatch(value, pattern)) throw Error(key, "must be a nonempty identifier with supported characters, without whitespace or control characters");
        return value;
    }

    internal static string DirectoryPath(IConfiguration configuration, string key, string fallback, string contentRoot)
    {
        var value = configuration[key] ?? fallback;
        try
        {
            if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException();
            return Path.GetFullPath(value, contentRoot);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or IOException)
        {
            throw Error(key, "must be a valid nonempty directory path");
        }
    }
}
