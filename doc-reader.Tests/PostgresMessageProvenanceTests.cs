using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Documents;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresMessageProvenanceTests
{
    [PostgreSqlFact]
    public async Task UpgradeLegacyHistoryPersistsCoordinatesAcrossContextsAndGuardsDowngrade()
    {
        await using var isolated = await Database.CreateAsync();
        var user = new AppUser { Username = "reader", NormalizedUsername = "READER", Role = "user", PasswordHash = "synthetic-hash" };
        var chat = new Chat { UserId = user.Id, Title = "legacy", CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow };
        await using (var db = isolated.CreateContext())
        {
            await db.GetService<IMigrator>().MigrateAsync("20261102164222_SystemRuntimeSettings");
            db.Users.Add(user); db.Chats.Add(chat); await db.SaveChangesAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO chat_messages (\"ChatId\",\"Role\",\"Content\",\"CreatedAtUtc\",\"UsedDocuments\",\"DocumentsSearched\",\"Sources\",\"Status\",\"DocumentAccessTracked\") VALUES ({chat.Id},'Assistant','LEGACY',{DateTime.UtcNow},false,0,ARRAY[]::text[],'Completed',true)");
            await db.Database.MigrateAsync();
            Assert.Empty((await db.ChatMessages.SingleAsync()).SourceFragments);
        }
        var document = new Document { OwnerId = user.Id, RelativePath = "report.pdf", ContentHash = new string('a', 64), ExtractionKey = new string('b', 64) };
        var reference = DocumentProvenanceResponseTests.Reference(document.Id);
        await using (var db = isolated.CreateContext())
        {
            db.Documents.Add(document);
            var message = await db.ChatMessages.SingleAsync();
            message.Sources = [document.RelativePath]; message.SourceFragments = [reference];
            message.DocumentReferences.Add(new() { DocumentId = document.Id });
            await db.SaveChangesAsync(); await db.Database.MigrateAsync();
        }
        await using (var db = isolated.CreateContext())
        {
            var message = await db.ChatMessages.Include(message => message.DocumentReferences).SingleAsync();
            Assert.Equal(reference, Assert.Single(message.SourceFragments));
            var library = new FileDocumentLibrary(new EfDocumentCatalogStore(db), new NoFiles(), new User(user.Id));
            Assert.Single(Assert.Single((await library.GetDocumentLinksAsync([message], default))[message.Id]).Fragments);
            var stored = await db.Documents.SingleAsync(); stored.ContentHash = new string('c', 64); await db.SaveChangesAsync();
            Assert.Empty(Assert.Single((await library.GetDocumentLinksAsync([message], default))[message.Id]).Fragments);
            stored.IsEnabled = false; await db.SaveChangesAsync();
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => library.GetDocumentLinksAsync([message], default));
            var error = await Assert.ThrowsAsync<PostgresException>(() => db.GetService<IMigrator>().MigrateAsync("20261102164222_SystemRuntimeSettings"));
            Assert.Equal("23514", error.SqlState);
        }
        await using (var db = isolated.CreateContext())
        {
            Assert.Equal("LEGACY", (await db.ChatMessages.SingleAsync()).Content);
            Assert.Equal(reference, Assert.Single((await db.ChatMessages.SingleAsync()).SourceFragments));
            var message = await db.ChatMessages.SingleAsync(); message.SourceFragments = []; await db.SaveChangesAsync();
            await db.GetService<IMigrator>().MigrateAsync("20261102164222_SystemRuntimeSettings");
            await db.Database.MigrateAsync();
            db.ChangeTracker.Clear(); Assert.Empty((await db.ChatMessages.SingleAsync()).SourceFragments);
        }
    }
    private sealed class User(Guid id) : ICurrentUser { public Guid UserId => id; public Guid SessionId => Guid.Empty; }
    private sealed class NoFiles : IDocumentContentReader { public Task<DocumentContentSnapshot> ReadAsync(string path, CancellationToken token) => throw new InvalidOperationException("History must use persisted metadata."); }
}
