using System.Text.Json.Serialization;

namespace doc_reader.Infrastructure.Configuration;

public sealed record EmbeddingOptions(bool OpenAi, Uri? BaseUrl = null)
{
    [JsonIgnore]
    public InferenceCredential? Credential { get; init; }
    public static EmbeddingOptions Native { get; } = new(false);

    internal static EmbeddingOptions Read(IConfiguration configuration)
    {
        var provider = configuration["EMBEDDING_PROVIDER"] ?? "ollama";
        if (provider == "ollama") return Native;
        if (provider != "openai") throw ConfigurationValue.Error("EMBEDDING_PROVIDER", "must be ollama or openai");
        if (!Uri.TryCreate(configuration["EMBEDDING_BASE_URL"]?.TrimEnd('/') + "/", UriKind.Absolute, out var uri) ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.AbsolutePath != "/v1/" ||
            (uri.Host != "embedding" && !uri.IsLoopback) || uri.Scheme is not ("http" or "https"))
            throw ConfigurationValue.Error("EMBEDDING_BASE_URL", "must be a loopback or embedding service HTTP(S) URL ending in /v1/");
        var credential = InferenceCredential.Read(configuration, "EMBEDDING_API_KEY");
        if (uri.Host == "embedding" && credential is null)
            throw ConfigurationValue.Error("EMBEDDING_API_KEY", "is required for the embedding service");
        return new(true, uri) { Credential = credential };
    }
}
