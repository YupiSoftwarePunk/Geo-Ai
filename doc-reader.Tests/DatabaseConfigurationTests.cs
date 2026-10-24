using doc_reader.Infrastructure.Configuration;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace doc_reader.Tests;

public sealed class DatabaseConfigurationTests
{
    private const string Secret = "AUDIT_SYNTHETIC_SECRET";
    private static IConfiguration Config(string? value) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:ChatDatabase"] = value })
        .Build();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void MissingConnectionHasActionableError(string? value)
    {
        var error = Assert.Throws<ApplicationConfigurationException>(() => DatabaseConfiguration.GetConnectionString(Config(value)));
        Assert.Contains(DatabaseConfiguration.EnvironmentKey, error.Message);
        Assert.Contains("required", error.Message);
    }

    [Theory]
    [InlineData("Host=localhost;Database=test;Username=test;Password=\"semi;colon\"")]
    [InlineData("Host=localhost;Database=test;Username=test")]
    [InlineData("Host=localhost;Port=5433;Database=test;Username=test;SSL Mode=Require")]
    public void ValidConfigurationIsPreservedWithoutConnecting(string value) =>
        Assert.Equal(value, DatabaseConfiguration.GetConnectionString(Config(value)));

    [Theory]
    [InlineData("Database=test;Username=test", "Host")]
    [InlineData("Host=localhost;Username=test", "Database")]
    [InlineData("Host=localhost;Database=test", "Username")]
    public void RequiredFieldsAreValidated(string value, string field)
    {
        var error = Assert.Throws<ApplicationConfigurationException>(() => DatabaseConfiguration.GetConnectionString(Config(value)));
        Assert.Contains(field, error.Message);
    }

    [Theory]
    [InlineData("Host=localhost;Port=AUDIT_SYNTHETIC_SECRET;Password=AUDIT_SYNTHETIC_SECRET")]
    [InlineData("Host=localhost;AUDIT_SYNTHETIC_SECRET=value")]
    [InlineData("Host=localhost;Password=\"AUDIT_SYNTHETIC_SECRET")]
    [InlineData("Host=localhost;Port=65536;Password=AUDIT_SYNTHETIC_SECRET")]
    [InlineData("Host=localhost;Port=0;Password=AUDIT_SYNTHETIC_SECRET")]
    public void ParserErrorsNeverExposeValuesOrInnerExceptions(string value)
    {
        var error = Assert.Throws<ApplicationConfigurationException>(() => DatabaseConfiguration.GetConnectionString(Config(value)));
        Assert.Contains(DatabaseConfiguration.EnvironmentKey, error.Message);
        Assert.DoesNotContain(Secret, error.ToString());
        Assert.Null(error.InnerException);
    }

    [Fact]
    public void LegacyKeyDoesNotSilentlySelectAnotherDatabase()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DATABASE_CONNECTION_STRING"] = "Host=localhost;Database=wrong;Username=test"
        }).Build();
        Assert.Throws<ApplicationConfigurationException>(() => DatabaseConfiguration.GetConnectionString(configuration));
    }
}
