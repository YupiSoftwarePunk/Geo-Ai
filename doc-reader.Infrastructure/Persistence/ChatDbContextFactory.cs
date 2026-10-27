using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using doc_reader.Infrastructure.Configuration;

namespace doc_reader.Infrastructure.Persistence;

public sealed class ChatDbContextFactory : IDesignTimeDbContextFactory<ChatDbContext>
{
    public ChatDbContext CreateDbContext(string[] args)
    {
        LocalEnvironment.Load();
        var configuration = new ConfigurationManager();
        configuration.AddEnvironmentVariables();
        configuration.AddCommandLine(args);
        // Migration tooling needs only the database secret, not bootstrap or TLS secrets.
        SecretConfiguration.AddSecretFile(configuration, "ConnectionStrings:ChatDatabase");
        return new ChatDbContext(new DbContextOptionsBuilder<ChatDbContext>()
            .UseNpgsql(DatabaseConfiguration.GetConnectionString(configuration))
            .Options);
    }
}
