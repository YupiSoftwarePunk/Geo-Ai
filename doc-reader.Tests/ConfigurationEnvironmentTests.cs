using doc_reader.Infrastructure.Persistence;
using doc_reader.Infrastructure.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace doc_reader.Tests;

[CollectionDefinition("Process environment", DisableParallelization = true)]
public sealed class ProcessEnvironmentCollection;

[Collection("Process environment")]
public sealed class ConfigurationEnvironmentTests : IDisposable
{
    private const string FileConnection = "Host=localhost;Database=from_file;Username=audit";
    private const string ProcessConnection = "Host=localhost;Database=from_process;Username=audit";
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "geo-ai-config-tests-" + Guid.NewGuid());
    private readonly string _previousDirectory = Directory.GetCurrentDirectory();
    private readonly Dictionary<string, string?> _previousValues = new[]
    {
        DatabaseConfiguration.EnvironmentKey, "ConnectionStrings:ChatDatabase",
        DatabaseConfiguration.EnvironmentKey + "_FILE", "ConnectionStrings:ChatDatabase_FILE",
        "INITIAL_ADMIN_PASSWORD_FILE", "Kestrel__Certificates__Default__Password_FILE"
    }.ToDictionary(key => key, Environment.GetEnvironmentVariable);

    public ConfigurationEnvironmentTests()
    {
        Directory.CreateDirectory(_directory);
        Directory.SetCurrentDirectory(_directory);
        foreach (var key in _previousValues.Keys) Environment.SetEnvironmentVariable(key, null);
    }

    [Fact]
    public void DotenvIsVisibleToConfigurationAndDesignTimeFactory()
    {
        File.WriteAllText(".env", $"{DatabaseConfiguration.EnvironmentKey}={FileConnection}\n");
        LocalEnvironment.Load();
        var configuration = new ConfigurationBuilder().AddEnvironmentVariables().Build();
        Assert.Equal(FileConnection, DatabaseConfiguration.GetConnectionString(configuration));
        using var database = new ChatDbContextFactory().CreateDbContext([]);
        Assert.Equal(FileConnection, database.Database.GetConnectionString());
    }

    [Fact]
    public void DeploymentEnvironmentWinsOverDotenv()
    {
        File.WriteAllText(".env", $"{DatabaseConfiguration.EnvironmentKey}={FileConnection}\n");
        Environment.SetEnvironmentVariable(DatabaseConfiguration.EnvironmentKey, ProcessConnection);
        LocalEnvironment.Load();
        using var database = new ChatDbContextFactory().CreateDbContext([]);
        Assert.Equal(ProcessConnection, database.Database.GetConnectionString());
    }

    [Fact]
    public void CommandLineOverridesEnvironmentForDesignTime()
    {
        Environment.SetEnvironmentVariable(DatabaseConfiguration.EnvironmentKey, ProcessConnection);
        using var database = new ChatDbContextFactory().CreateDbContext([
            "--ConnectionStrings:ChatDatabase", FileConnection
        ]);
        Assert.Equal(FileConnection, database.Database.GetConnectionString());
    }

    [Fact]
    public void DesignTimeCombinesSecretFileWithValidatedBackendConfiguration()
    {
        var path = Path.Combine(_directory, "database-secret");
        File.WriteAllText(path, FileConnection + "\r\n");
        Environment.SetEnvironmentVariable(DatabaseConfiguration.EnvironmentKey, ProcessConnection);

        using var database = new ChatDbContextFactory().CreateDbContext([
            "--ConnectionStrings:ChatDatabase_FILE", path
        ]);

        Assert.Equal(FileConnection, database.Database.GetConnectionString());
        Assert.Equal(ProcessConnection, Environment.GetEnvironmentVariable(DatabaseConfiguration.EnvironmentKey));
    }

    [Fact]
    public void DesignTimeValidatesConnectionStringLoadedFromSecretFile()
    {
        var path = Path.Combine(_directory, "database-secret");
        File.WriteAllText(path, "Host=localhost;Password=SYNTHETIC_SECRET");

        var error = Assert.Throws<ApplicationConfigurationException>(() => new ChatDbContextFactory().CreateDbContext([
            "--ConnectionStrings:ChatDatabase_FILE", path
        ]));

        Assert.Contains("Database", error.Message);
        Assert.Contains("Username", error.Message);
        Assert.DoesNotContain("SYNTHETIC_SECRET", error.ToString());
    }

    [Fact]
    public void DesignTimeDoesNotFallBackToImplicitDatabase()
    {
        var error = Assert.Throws<ApplicationConfigurationException>(() => new ChatDbContextFactory().CreateDbContext([]));
        Assert.Contains(DatabaseConfiguration.EnvironmentKey, error.Message);
    }

    [Fact]
    public void DatabaseSecretFileIsSharedByRuntimeAndDesignTimeWithoutChangingEnvironment()
    {
        File.WriteAllText("database-secret", FileConnection + "\r\n");
        Environment.SetEnvironmentVariable(DatabaseConfiguration.EnvironmentKey, ProcessConnection);
        Environment.SetEnvironmentVariable(DatabaseConfiguration.EnvironmentKey + "_FILE", Path.Combine(_directory, "database-secret"));
        var runtimeConfiguration = new ConfigurationManager();
        runtimeConfiguration.AddEnvironmentVariables();
        SecretConfiguration.AddSecretFiles(runtimeConfiguration);

        using var database = new ChatDbContextFactory().CreateDbContext([]);
        Assert.Equal(FileConnection, DatabaseConfiguration.GetConnectionString(runtimeConfiguration));
        Assert.Equal(FileConnection, database.Database.GetConnectionString());
        Assert.Equal(ProcessConnection, Environment.GetEnvironmentVariable(DatabaseConfiguration.EnvironmentKey));
    }

    [Fact]
    public void DotenvCanSelectDatabaseSecretFile()
    {
        File.WriteAllText("database-secret", FileConnection);
        File.WriteAllText(".env", $"{DatabaseConfiguration.EnvironmentKey}_FILE=database-secret\n");
        using var database = new ChatDbContextFactory().CreateDbContext([]);
        Assert.Equal(FileConnection, database.Database.GetConnectionString());
    }

    [Fact]
    public void CommandLineCanOverrideSecretFileReferenceButNotSecretFileValue()
    {
        File.WriteAllText("selected-secret", FileConnection);
        Environment.SetEnvironmentVariable(DatabaseConfiguration.EnvironmentKey + "_FILE", "missing-secret");
        using var database = new ChatDbContextFactory().CreateDbContext([
            "--ConnectionStrings:ChatDatabase_FILE", "selected-secret",
            "--ConnectionStrings:ChatDatabase", ProcessConnection
        ]);
        Assert.Equal(FileConnection, database.Database.GetConnectionString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("\r\n  ")]
    [InlineData("Host=localhost;Port=AUDIT_SYNTHETIC_SECRET;Password=AUDIT_SYNTHETIC_SECRET")]
    public void InvalidDatabaseSecretFailsSafelyWithoutFallingBack(string? content)
    {
        const string path = "AUDIT_SYNTHETIC_SECRET";
        if (content is not null) File.WriteAllText(path, content);
        Environment.SetEnvironmentVariable(DatabaseConfiguration.EnvironmentKey, ProcessConnection);
        Environment.SetEnvironmentVariable(DatabaseConfiguration.EnvironmentKey + "_FILE", path);
        var error = Assert.Throws<ApplicationConfigurationException>(() => new ChatDbContextFactory().CreateDbContext([]));
        Assert.Contains("ChatDatabase", error.Message);
        Assert.DoesNotContain(path, error.ToString());
        Assert.Null(error.InnerException);
    }

    [Fact]
    public void DesignTimeDoesNotReadUnrelatedBootstrapOrCertificateSecrets()
    {
        Environment.SetEnvironmentVariable(DatabaseConfiguration.EnvironmentKey, ProcessConnection);
        Environment.SetEnvironmentVariable("INITIAL_ADMIN_PASSWORD_FILE", "missing-admin-secret");
        Environment.SetEnvironmentVariable("Kestrel__Certificates__Default__Password_FILE", "missing-tls-secret");
        using var database = new ChatDbContextFactory().CreateDbContext([]);
        Assert.Equal(ProcessConnection, database.Database.GetConnectionString());
    }

    [Fact]
    public void InvalidDotenvDoesNotExposeItsContents()
    {
        File.WriteAllText(".env", "INVALID LINE AUDIT_SYNTHETIC_SECRET\n");
        var error = Assert.Throws<ApplicationConfigurationException>(() => LocalEnvironment.Load());
        Assert.Contains(".env", error.Message);
        Assert.DoesNotContain("AUDIT_SYNTHETIC_SECRET", error.ToString());
        Assert.Null(error.InnerException);
    }

    public void Dispose()
    {
        foreach (var entry in _previousValues) Environment.SetEnvironmentVariable(entry.Key, entry.Value);
        Directory.SetCurrentDirectory(_previousDirectory);
        // This directory was created uniquely by this fixture, not supplied by configuration.
        Directory.Delete(_directory, recursive: true);
    }
}
