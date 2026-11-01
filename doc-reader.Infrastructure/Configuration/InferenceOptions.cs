using System.Text.Json.Serialization;
namespace doc_reader.Infrastructure.Configuration;

public enum InferenceProvider { Ollama, OpenAi }
public sealed record InferenceOptions(InferenceProvider Provider, Uri? BaseUrl = null)
{
    [JsonIgnore]
    public InferenceCredential? Credential { get; init; }
    public static InferenceOptions Native { get; } = new(InferenceProvider.Ollama);
    public static InferenceOptions Read(IConfiguration configuration)
    {
        var provider = configuration["INFERENCE_PROVIDER"] ?? "ollama";
        var credential = InferenceCredential.Read(configuration);
        if (provider == "ollama") return Native with { Credential = credential };
        if (provider != "openai") throw ConfigurationValue.Error("INFERENCE_PROVIDER", "must be ollama or openai");
        if (!Uri.TryCreate(configuration["INFERENCE_BASE_URL"]?.TrimEnd('/') + "/", UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https"))
            throw ConfigurationValue.Error("INFERENCE_BASE_URL", "must be a loopback IP HTTP(S) API base URL without credentials, query or fragment");
        InferenceEndpointPolicy.Validate(uri, "INFERENCE_BASE_URL");
        return new(InferenceProvider.OpenAi, uri) { Credential = credential };
    }
}
