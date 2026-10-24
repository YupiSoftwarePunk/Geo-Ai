using System.Globalization;
using doc_reader.Infrastructure.Configuration;

namespace doc_reader.Infrastructure.Health;

public sealed record HealthProbeOptions(Uri OllamaEndpoint, Uri QdrantEndpoint, TimeSpan Timeout)
{
    public static HealthProbeOptions FromConfiguration(IConfiguration configuration)
    {
        var timeoutText = configuration["HEALTH_CHECK_TIMEOUT_SECONDS"] ?? "2";
        if (!int.TryParse(timeoutText, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) ||
            seconds <= 0 || seconds > int.MaxValue / 1000)
            throw new ApplicationConfigurationException("HEALTH_CHECK_TIMEOUT_SECONDS must be a positive integer no greater than 2147483.");

        if (!Uri.TryCreate((configuration["OLLAMA_URL"] ?? "http://localhost:11434").TrimEnd('/') + "/", UriKind.Absolute, out var ollama) ||
            (ollama.Scheme != "http" && ollama.Scheme != "https") ||
            !string.IsNullOrEmpty(ollama.UserInfo) || !string.IsNullOrEmpty(ollama.Query) || !string.IsNullOrEmpty(ollama.Fragment))
            throw new ApplicationConfigurationException("OLLAMA_URL must be an absolute HTTP(S) URL without credentials, query or fragment.");

        if (!int.TryParse(configuration["QDRANT_HTTP_PORT"] ?? "6333", out var port) || port is < 1 or > 65535)
            throw new ApplicationConfigurationException("QDRANT_HTTP_PORT must be between 1 and 65535.");
        var host = configuration["QDRANT_HOST"] ?? "localhost";
        if (Uri.CheckHostName(host) == UriHostNameType.Unknown)
            throw new ApplicationConfigurationException("QDRANT_HOST must be a hostname or IP address without a scheme or path.");

        return new(new Uri(ollama, "api/tags"), new UriBuilder("http", host, port, "healthz").Uri, TimeSpan.FromSeconds(seconds));
    }
}
