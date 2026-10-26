using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace doc_reader.Tests;

public sealed class ArchitectureTests
{
    [Fact]
    public void DomainDoesNotReferenceOuterLayers()
    {
        var references = typeof(Chat).Assembly.GetReferencedAssemblies();
        Assert.DoesNotContain(references, reference => reference.Name!.StartsWith("doc-reader"));
        Assert.DoesNotContain(references, reference => reference.Name!.StartsWith("Microsoft.AspNetCore") || reference.Name.StartsWith("Microsoft.EntityFrameworkCore"));
    }

    [Fact]
    public void ApplicationReferencesOnlyDomainAmongProjectLayers()
    {
        var references = typeof(ChatService).Assembly.GetReferencedAssemblies();
        Assert.Equal(new[] { "doc-reader.Domain" }, references.Where(reference => reference.Name!.StartsWith("doc-reader")).Select(reference => reference.Name));
        Assert.DoesNotContain(references, reference => reference.Name!.StartsWith("Microsoft.AspNetCore") || reference.Name.StartsWith("Microsoft.EntityFrameworkCore"));
    }

    [Fact]
    public void InfrastructureDoesNotReferenceApi()
    {
        var references = typeof(ChatDbContext).Assembly.GetReferencedAssemblies();
        Assert.DoesNotContain(references, reference => reference.Name == "doc-reader");
    }

    [Fact]
    public void MovingEntitiesAndMigrationsDoesNotChangeTheDatabaseModel()
    {
        using var database = new ChatDbContext(new DbContextOptionsBuilder<ChatDbContext>()
            .UseNpgsql("Host=127.0.0.1;Database=architecture-test;Username=test")
            .Options);
        Assert.False(database.Database.HasPendingModelChanges());
        Assert.Equal(new[] { "20261019110116_InitialChatSchema", "20261020084057_AccountsAndChatOwnership" }, database.Database.GetMigrations());
    }
}
