using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace doc_reader.Data;

public sealed class ChatDbContextFactory : IDesignTimeDbContextFactory<ChatDbContext>
{
    public ChatDbContext CreateDbContext(string[] args)
    {
        var configuration = new ConfigurationManager();
        configuration.AddEnvironmentVariables();
        SecretConfiguration.AddSecretFiles(configuration);
        return new ChatDbContext(new DbContextOptionsBuilder<ChatDbContext>()
            .UseNpgsql(configuration.GetConnectionString("ChatDatabase") ?? "Host=localhost;Database=docreader")
            .Options);
    }
}
