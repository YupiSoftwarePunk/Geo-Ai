using doc_reader.Infrastructure.Configuration;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace doc_reader.Tests;

public sealed class SecretConfigurationTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "geo-ai-secret-tests-" + Guid.NewGuid().ToString("N"));

    public SecretConfigurationTests() => Directory.CreateDirectory(_directory);

    [Theory]
    [InlineData("ConnectionStrings:ChatDatabase")]
    [InlineData("INITIAL_ADMIN_PASSWORD")]
    [InlineData("INFERENCE_API_KEY")]
    [InlineData("Kestrel:Certificates:Default:Password")]
    public void MountedSecretOverridesDirectValueAndOnlyTrimsLineEndings(string key)
    {
        var path = Path.Combine(_directory, "secret");
        File.WriteAllText(path, "  synthetic secret with spaces  \r\n");
        using var configuration = new ConfigurationManager();
        configuration[key] = "direct-value";
        configuration[key + "_FILE"] = path;

        SecretConfiguration.AddSecretFiles(configuration);

        Assert.Equal("  synthetic secret with spaces  ", configuration[key]);
        Assert.Equal(path, configuration[key + "_FILE"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void UnconfiguredFilePreservesDirectConfiguration(string? path)
    {
        using var configuration = new ConfigurationManager();
        configuration["INITIAL_ADMIN_PASSWORD"] = "direct-value";
        configuration["INITIAL_ADMIN_PASSWORD_FILE"] = path;

        SecretConfiguration.AddSecretFiles(configuration);

        Assert.Equal("direct-value", configuration["INITIAL_ADMIN_PASSWORD"]);
        Assert.Null(configuration.GetConnectionString("ChatDatabase"));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("empty")]
    [InlineData("whitespace")]
    [InlineData("directory")]
    public void InvalidSecretFailsWithSanitizedConfigurationError(string scenario)
    {
        var path = Path.Combine(_directory, "SYNTHETIC_SECRET");
        if (scenario == "empty") File.WriteAllText(path, "");
        if (scenario == "whitespace") File.WriteAllText(path, " \r\n");
        if (scenario == "directory") Directory.CreateDirectory(path);
        using var configuration = new ConfigurationManager();
        configuration["INITIAL_ADMIN_PASSWORD"] = "direct-value";
        configuration["INITIAL_ADMIN_PASSWORD_FILE"] = path;

        var error = Assert.Throws<ApplicationConfigurationException>(() => SecretConfiguration.AddSecretFiles(configuration));

        Assert.Contains("INITIAL_ADMIN_PASSWORD", error.Message);
        Assert.DoesNotContain("SYNTHETIC_SECRET", error.ToString());
        Assert.DoesNotContain("direct-value", error.ToString());
        Assert.Null(error.InnerException);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);
}
