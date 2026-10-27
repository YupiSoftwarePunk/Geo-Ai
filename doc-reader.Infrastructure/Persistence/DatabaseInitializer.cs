using doc_reader.Application.Services;
using Microsoft.EntityFrameworkCore;

namespace doc_reader.Infrastructure.Persistence;

public static class DatabaseInitializer
{
    public static async Task InitializeDatabaseAsync(this IServiceProvider services, string? adminUsername, string? adminPassword)
    {
        await using var scope = services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<ChatDbContext>();
        await database.Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<AccountService>().BootstrapAsync(adminUsername, adminPassword);
    }
}
