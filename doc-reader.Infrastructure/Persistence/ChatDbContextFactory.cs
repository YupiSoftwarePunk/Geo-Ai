using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using doc_reader.Infrastructure.Configuration;

namespace doc_reader.Infrastructure.Persistence;

public sealed class ChatDbContextFactory : IDesignTimeDbContextFactory<ChatDbContext>
{
    public ChatDbContext CreateDbContext(string[] args)
    {
        LocalEnvironment.Load();
        var configuration = new ConfigurationBuilder()
            .AddEnvironmentVariables()
            .AddCommandLine(args)
            .Build();
        return new ChatDbContext(new DbContextOptionsBuilder<ChatDbContext>()
            .UseNpgsql(DatabaseConfiguration.GetConnectionString(configuration))
            .Options);
    }
}
