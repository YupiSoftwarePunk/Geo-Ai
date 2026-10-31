using System.Globalization;
using doc_reader.Infrastructure.Configuration;

namespace doc_reader.Infrastructure.Health;

public sealed record HealthProbeOptions(Uri OllamaEndpoint, Uri QdrantEndpoint, TimeSpan Timeout)
{
    public string InferenceName { get; init; } = "ollama";
    public static HealthProbeOptions FromConfiguration(IConfiguration configuration, ServiceEndpoints? endpoints = null)
    {
        var timeoutText = configuration["HEALTH_CHECK_TIMEOUT_SECONDS"] ?? "2";
        if (!int.TryParse(timeoutText, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) ||
            seconds <= 0 || seconds > int.MaxValue / 1000)
            throw new ApplicationConfigurationException("HEALTH_CHECK_TIMEOUT_SECONDS must be a positive integer no greater than 2147483.");

        endpoints ??= ServiceEndpoints.Read(configuration);
        var inference = InferenceOptions.Read(configuration);
        return new(inference.BaseUrl is null ? endpoints.OllamaHealth : new Uri(inference.BaseUrl, "models"), endpoints.QdrantHealth, TimeSpan.FromSeconds(seconds))
        { InferenceName = inference.Provider == InferenceProvider.OpenAi ? "inference" : "ollama" };
    }
}
