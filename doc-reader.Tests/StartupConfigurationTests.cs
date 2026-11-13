using System.Diagnostics;
using doc_reader.Infrastructure.Persistence;
using doc_reader.Infrastructure.Configuration;
using Xunit;

namespace doc_reader.Tests;

public sealed class StartupConfigurationTests
{
    [Fact]
    public void StartupDiagnosticDoesNotForwardExceptionText()
    {
        var diagnostic = SafeConfigurationDiagnostic.Format(new ApplicationConfigurationException(
            "INFERENCE_MODEL password=TOP_SECRET_KEY; dialog=FULL_DIALOG_SECRET"));
        Assert.Contains("INFERENCE_MODEL", diagnostic);
        Assert.DoesNotContain("TOP_SECRET_KEY", diagnostic);
        Assert.DoesNotContain("FULL_DIALOG_SECRET", diagnostic);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Host=localhost;Port=AUDIT_SYNTHETIC_SECRET;Password=AUDIT_SYNTHETIC_SECRET")]
    [InlineData("Host=localhost;Password=AUDIT_SYNTHETIC_SECRET")]
    public async Task InvalidConfigurationStopsBeforeMigrationsWithoutExposingValues(string? value)
    {
        var result = await RunAsync(value);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Configuration error:", result.Output);
        Assert.Contains(DatabaseConfiguration.EnvironmentKey, result.Output);
        Assert.DoesNotContain("AUDIT_SYNTHETIC_SECRET", result.Output);
        Assert.DoesNotContain("Unhandled exception", result.Output);
        Assert.DoesNotContain("Microsoft.EntityFrameworkCore", result.Output);
        Assert.DoesNotContain("Now listening", result.Output);
    }

    [Fact]
    public async Task MissingSecretFileStopsBeforeMigrationsWithoutExposingPath()
    {
        var path = Path.Combine(Path.GetTempPath(), "SYNTHETIC_SECRET-" + Guid.NewGuid().ToString("N"));
        var result = await RunAsync("Host=127.0.0.1;Port=1;Database=audit;Username=audit",
            setting: new("ConnectionStrings__ChatDatabase_FILE", path));
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Configuration error:", result.Output);
        Assert.Contains("ConnectionStrings:ChatDatabase", result.Output);
        Assert.DoesNotContain("SYNTHETIC_SECRET", result.Output);
        Assert.DoesNotContain("Unhandled exception", result.Output);
        Assert.DoesNotContain("Microsoft.EntityFrameworkCore", result.Output);
    }

    [Fact]
    public async Task MalformedDotenvIsAlsoSanitizedAtStartup()
    {
        var result = await RunAsync(null, "INVALID LINE AUDIT_SYNTHETIC_SECRET\n");
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Could not load the local .env", result.Output);
        Assert.DoesNotContain("AUDIT_SYNTHETIC_SECRET", result.Output);
        Assert.DoesNotContain("Unhandled exception", result.Output);
    }

    [Theory]
    [InlineData("ConnectionStrings__ChatDatabase_FILE")]
    [InlineData("INITIAL_ADMIN_PASSWORD_FILE")]
    [InlineData("Kestrel__Certificates__Default__Password_FILE")]
    public async Task UnreadableSecretStopsSafelyBeforeDatabaseAccess(string key)
    {
        var result = await RunAsync("Host=127.0.0.1;Port=1;Database=audit;Username=audit",
            setting: new(key, "AUDIT_SYNTHETIC_SECRET"));
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Configuration error:", result.Output);
        Assert.Contains("secret file", result.Output);
        Assert.DoesNotContain("AUDIT_SYNTHETIC_SECRET", result.Output);
        Assert.DoesNotContain("Unhandled exception", result.Output);
        Assert.DoesNotContain("Microsoft.EntityFrameworkCore", result.Output);
    }

    [Theory]
    [InlineData("OLLAMA_MODEL", "SYNTHETIC_SECRET --flag")]
    [InlineData("OLLAMA_NUM_PARALLEL", "0")]
    [InlineData("OLLAMA_MAX_QUEUE", "0")]
    [InlineData("QDRANT_GRPC_PORT", "SYNTHETIC_SECRET")]
    [InlineData("RAG_CHUNK_OVERLAP", "99999")]
    [InlineData("START_LOCAL_SERVICES", "SYNTHETIC_SECRET")]
    [InlineData("AUTH_REQUIRE_HTTPS", "SYNTHETIC_SECRET")]
    [InlineData("API_MAX_PAGE_SIZE", "SYNTHETIC_SECRET")]
    [InlineData("API_DEFAULT_PAGE_SIZE", "0")]
    public async Task ModelAndStorageConfigurationFailsBeforeDatabaseAccess(string key, string value)
    {
        var result = await RunAsync("Host=127.0.0.1;Port=1;Database=audit;Username=audit", setting: new(key, value));
        Assert.Equal(1, result.ExitCode);
        Assert.Contains(key, result.Output);
        Assert.DoesNotContain("SYNTHETIC_SECRET", result.Output);
        Assert.DoesNotContain("Unhandled exception", result.Output);
        Assert.DoesNotContain("Microsoft.EntityFrameworkCore", result.Output);
    }

    private static async Task<(int ExitCode, string Output)> RunAsync(string? value, string? dotenv = null, KeyValuePair<string, string>? setting = null)
    {
        var directory = Path.Combine(Path.GetTempPath(), "geo-ai-startup-tests-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            if (dotenv is not null) await File.WriteAllTextAsync(Path.Combine(directory, ".env"), dotenv);
            var start = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = directory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            start.ArgumentList.Add(typeof(doc_reader.Api.Controllers.HealthController).Assembly.Location);
            start.Environment.Remove(DatabaseConfiguration.EnvironmentKey);
            start.Environment.Remove("ConnectionStrings:ChatDatabase");
            start.Environment.Remove("DATABASE_CONNECTION_STRING");
            foreach (var key in new[] { "ConnectionStrings__ChatDatabase_FILE", "ConnectionStrings:ChatDatabase_FILE",
                "INITIAL_ADMIN_PASSWORD_FILE", "Kestrel__Certificates__Default__Password_FILE", "Kestrel:Certificates:Default:Password_FILE" })
                start.Environment.Remove(key);
            start.Environment["DOTNET_ENVIRONMENT"] = "Production";
            start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
            start.Environment["START_LOCAL_SERVICES"] = "false";
            if (value is not null) start.Environment[DatabaseConfiguration.EnvironmentKey] = value;
            if (setting.HasValue) start.Environment[setting.Value.Key] = setting.Value.Value;
            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try { await process.WaitForExitAsync(timeout.Token); }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync();
                }
            }
            return (process.ExitCode, await stdout + await stderr);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
