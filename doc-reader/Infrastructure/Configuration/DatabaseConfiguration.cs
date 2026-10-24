using Npgsql;

namespace doc_reader.Infrastructure.Configuration;

public static class DatabaseConfiguration
{
    public const string ConnectionName = "ChatDatabase";
    public const string EnvironmentKey = "ConnectionStrings__ChatDatabase";

    public static string GetConnectionString(IConfiguration configuration)
    {
        var value = configuration.GetConnectionString(ConnectionName);
        if (string.IsNullOrWhiteSpace(value))
            throw new ApplicationConfigurationException($"Set {EnvironmentKey} (ConnectionStrings:ChatDatabase). The database connection string is required.");

        NpgsqlConnectionStringBuilder settings;
        try
        {
            settings = new NpgsqlConnectionStringBuilder(value);
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or OverflowException)
        {
            // Parser exceptions can contain supplied values. Never retain the inner exception.
            throw new ApplicationConfigurationException($"{EnvironmentKey} is invalid. Check PostgreSQL connection-string syntax, supported keywords and value types (Port: 1–65535).");
        }

        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(settings.Host)) missing.Add("Host");
        if (string.IsNullOrWhiteSpace(settings.Database)) missing.Add("Database");
        if (string.IsNullOrWhiteSpace(settings.Username)) missing.Add("Username");
        if (missing.Count > 0)
            throw new ApplicationConfigurationException($"{EnvironmentKey} must specify: {string.Join(", ", missing)}.");

        // Password is not mandatory here: PostgreSQL also supports passfiles and other authentication methods.
        return value;
    }
}

public sealed class ApplicationConfigurationException(string message) : Exception(message);
