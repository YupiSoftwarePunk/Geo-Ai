using System.Net;
namespace doc_reader.Infrastructure.Configuration;

public enum InferenceProvider { Ollama, OpenAi }
public sealed record InferenceOptions(InferenceProvider Provider, Uri? BaseUrl = null)
{
    public static InferenceOptions Native { get; } = new(InferenceProvider.Ollama);
    public static InferenceOptions Read(IConfiguration configuration)
    {
        var provider = configuration["INFERENCE_PROVIDER"] ?? "ollama";
        if (provider == "ollama") return Native;
        if (provider != "openai") throw ConfigurationValue.Error("INFERENCE_PROVIDER", "must be ollama or openai");
        if (!Uri.TryCreate(configuration["INFERENCE_BASE_URL"]?.TrimEnd('/') + "/", UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0 ||
            !IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip) || !IPAddress.IsLoopback(ip))
            throw ConfigurationValue.Error("INFERENCE_BASE_URL", "must be a loopback IP HTTP(S) API base URL without credentials, query or fragment");
        return new(InferenceProvider.OpenAi, uri);
    }
}
