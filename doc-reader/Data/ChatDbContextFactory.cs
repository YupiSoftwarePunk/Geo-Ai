using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace doc_reader.Data;

public sealed class ChatDbContextFactory : IDesignTimeDbContextFactory<ChatDbContext>
{
    public ChatDbContext CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<ChatDbContext>()
        .UseNpgsql(Environment.GetEnvironmentVariable("ConnectionStrings__ChatDatabase")
            ?? "Host=localhost;Database=docreader")
        .Options);
}
