using Microsoft.Extensions.Configuration;

namespace doc_reader.Infrastructure.Configuration;

/// <summary>Loads deployment secrets at startup without putting values in the process environment.</summary>
public static class SecretConfiguration
{
    public static void AddSecretFiles(ConfigurationManager configuration)
    {
        foreach (var key in new[]
        {
            "ConnectionStrings:ChatDatabase",
            "INITIAL_ADMIN_PASSWORD",
            "INFERENCE_API_KEY",
            "EMBEDDING_API_KEY",
            "Kestrel:Certificates:Default:Password"
        })
        {
            AddSecretFile(configuration, key);
        }
    }

    public static void AddSecretFile(ConfigurationManager configuration, string key)
    {
        // File-backed secrets take precedence over the configured inline value.
        var path = configuration[key + "_FILE"];
        if (string.IsNullOrWhiteSpace(path)) return;

        string value;
        try
        {
            value = File.ReadAllText(path).TrimEnd('\r', '\n');
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // File errors can include paths supplied by operators; never log their contents or inner exception.
            throw new ApplicationConfigurationException($"The secret file for {key} could not be read.");
        }

        if (string.IsNullOrWhiteSpace(value))
            throw new ApplicationConfigurationException($"The secret file for {key} is empty.");

        configuration.AddInMemoryCollection(new Dictionary<string, string?> { [key] = value });
    }
}
