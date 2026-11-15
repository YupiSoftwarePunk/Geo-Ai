using doc_reader.Application.Exceptions;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Documents;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresDocumentFragmentTests
{
    private const string Previous = "20261027131032_ChatAgentVersionBinding";

    [PostgreSqlFact]
    public async Task DowngradeRejectsLossOfArchivedSourceVersionsWithCheckViolation()
    {
        await using var fixture = await Fixture.CreateAsync();
        var document = await fixture.RegisterAsync("first.txt", [fixture.SourceId]);
        await using var database = fixture.Database.CreateContext();
        var before = await database.Database.SqlQueryRaw<byte[]>("SELECT \"Content\" AS \"Value\" FROM document_version_bytes").SingleAsync();
        var error = await Assert.ThrowsAsync<PostgresException>(() => database.GetService<IMigrator>().MigrateAsync("20261113000200_DocumentIndexRemovals"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        var after = await database.Database.SqlQueryRaw<byte[]>("SELECT \"Content\" AS \"Value\" FROM document_version_bytes").SingleAsync();
        Assert.Equal(before, after);
        await database.Database.MigrateAsync();
        Assert.Equal(document.Id, (await database.Documents.AsNoTracking().SingleAsync()).Id);
    }

    [PostgreSqlFact]
    public async Task MetadataFragmentsAndSourcesPersistAndRepeatedRefreshDoesNotAccumulateDuplicates()
    {
        await using var fixture = await Fixture.CreateAsync();
        var document = await fixture.RegisterAsync("first.txt", [fixture.SourceId, fixture.SourceId]);
        Guid[] ids;
        await using (var database = fixture.Database.CreateContext())
        {
            var saved = await database.Documents.SingleAsync();
            Assert.Equal("first.txt", saved.FileName); Assert.Equal("text/plain", saved.MediaType);
            Assert.Equal(new FileInfo(Path.Combine(fixture.Root, "first.txt")).Length, saved.SizeBytes);
            Assert.NotNull(saved.ModifiedAtUtc); Assert.NotNull(saved.ExtractionKey);
            var fragments = await new EfDocumentCatalogStore(database).ReadFragmentsAsync(fixture.Reader.Id, document.Id, default);
            Assert.True(fragments.Count > 1);
            ids = fragments.Select(fragment => fragment.Id).ToArray();
            Assert.All(fragments, fragment => { Assert.Equal(saved.ContentHash, fragment.ContentHash); Assert.Equal(saved.ExtractionKey, fragment.ExtractionKey); });
            Assert.Equal(Enumerable.Range(0, fragments.Count), fragments.Select(fragment => fragment.Ordinal));
            Assert.Single(await database.DocumentKnowledgeSources.ToArrayAsync());
        }
        // Repeat with the same scoped context as well as the same bytes/settings.
        await using (var database = fixture.Database.CreateContext())
        {
            var service = fixture.Service(database);
            await service.RefreshAsync(fixture.Admin.Id, document.Id, "refresh-one", default);
            await service.RefreshAsync(fixture.Admin.Id, document.Id, "refresh-two", default);
            Assert.Equal(ids, await database.DocumentFragments.OrderBy(fragment => fragment.Ordinal).Select(fragment => fragment.Id).ToArrayAsync());
        }
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "first.txt"), "REPLACED_TEXT");
        await fixture.EditAsync(service => service.RefreshAsync(fixture.Admin.Id, document.Id, "refresh-new", default));
        await using var check = fixture.Database.CreateContext();
        await check.Database.MigrateAsync();
        var current = await check.DocumentFragments.SingleAsync();
        Assert.Equal("REPLACED_TEXT", current.Text); Assert.DoesNotContain(current.Id, ids);
        Assert.Equal(1, await check.DocumentKnowledgeSources.CountAsync());
        Assert.All(await check.AuditEvents.ToArrayAsync(), entry => Assert.DoesNotContain("REPLACED_TEXT", entry.Changes ?? ""));
        Assert.Equal(27, (await check.Database.GetAppliedMigrationsAsync()).Count());
    }

    [PostgreSqlFact]
    public async Task RegistrationAndSourceErrorsRollBackMetadataFragmentsAssignmentsAndAudit()
    {
        await using var fixture = await Fixture.CreateAsync();
        var document = await fixture.RegisterAsync("first.txt", [fixture.SourceId]);
        var duplicate = await Assert.ThrowsAsync<doc_reader.Application.Exceptions.DocumentRegistrationConflictException>(() => fixture.RegisterAsync("first.txt", []));
        Assert.False(duplicate.ContentChanged);
        var unknown = await Assert.ThrowsAsync<DbUpdateException>(() => fixture.RegisterAsync("copy.txt", [Guid.NewGuid()]));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, Assert.IsType<PostgresException>(unknown.InnerException).SqlState);
        await Assert.ThrowsAsync<DbUpdateException>(() => fixture.EditAsync(service => service.ReplaceSourcesAsync(fixture.Admin.Id, document.Id, [Guid.NewGuid()], "bad-source", default)));
        await fixture.Database.AssertDatabaseErrorAsync(database =>
        {
            database.DocumentFragments.Add(new DocumentFragment { Id = Guid.NewGuid(), DocumentId = document.Id, Ordinal = 0, Text = "duplicate", ContentHash = document.ContentHash, ExtractionKey = document.ExtractionKey! });
            return database.SaveChangesAsync();
        }, PostgresErrorCodes.UniqueViolation);
        await fixture.Database.AssertDatabaseErrorAsync(database => database.KnowledgeSources.Where(source => source.Id == fixture.SourceId).ExecuteDeleteAsync(), PostgresErrorCodes.RestrictViolation);
        await using (var check = fixture.Database.CreateContext())
        {
            Assert.Single(await check.Documents.ToArrayAsync());
            Assert.Single(await check.DocumentKnowledgeSources.ToArrayAsync());
            Assert.Equal(1, await check.AuditEvents.CountAsync(entry => entry.EntityType == "document"));
            Assert.Equal(fixture.SourceId, (await check.DocumentKnowledgeSources.SingleAsync()).KnowledgeSourceId);
        }
        // Identical content at another source path is a distinct file with independent ownership/ACL.
        var copy = await fixture.RegisterAsync("copy.txt", []);
        Assert.NotEqual(document.Id, copy.Id); Assert.Equal(document.ContentHash, copy.ContentHash);
    }

    [PostgreSqlFact]
    public async Task FragmentReadUsesDocumentAclAndSourceAssignmentsNeverGrantContentAccess()
    {
        await using var fixture = await Fixture.CreateAsync();
        var document = await fixture.RegisterAsync("first.txt", [fixture.SourceId]);
        await using (var database = fixture.Database.CreateContext())
        {
            var store = new EfDocumentCatalogStore(database);
            Assert.NotEmpty(await store.ReadFragmentsAsync(fixture.Reader.Id, document.Id, default));
            Assert.True(await new EfKnowledgeSourceStore(database).CanManageAsync(fixture.KnowledgeAdmin.Id, fixture.SourceId, default));
            foreach (var user in new[] { fixture.Admin, fixture.KnowledgeAdmin })
                await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => store.ReadFragmentsAsync(user.Id, document.Id, default));
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => fixture.Service(database).ReplaceSourcesAsync(fixture.KnowledgeAdmin.Id, document.Id, [], "denied", default));
        }
        await fixture.EditAsync(service => service.ReplaceSourcesAsync(fixture.Admin.Id, document.Id, [], "sources-clear", default));
        await fixture.EditAsync(service => service.ReplaceAccessAsync(fixture.Admin.Id, document.Id, [], [], "reader-revoked", default));
        await using var check = fixture.Database.CreateContext();
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => new EfDocumentCatalogStore(check).ReadFragmentsAsync(fixture.Reader.Id, document.Id, default));
        Assert.Empty(await check.DocumentKnowledgeSources.ToArrayAsync());
        Assert.NotEmpty(await new EfDocumentCatalogStore(check).ReadFragmentsAsync(fixture.Owner.Id, document.Id, default));
        await fixture.EditAsync(service => service.SetEnabledAsync(fixture.Admin.Id, document.Id, false, "disabled", default));
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => new EfDocumentCatalogStore(check).ReadFragmentsAsync(fixture.Owner.Id, document.Id, default));
    }

    [PostgreSqlFact]
    public async Task UpgradeLeavesUnknownLegacyMetadataNullAndRefreshProtectsAgainstDestructiveDown()
    {
        await using var fixture = await Fixture.CreateAsync(Previous);
        var id = Guid.NewGuid();
        var content = await new DocumentContentReader(fixture.Options, settings: TestDocumentLimits.Settings).ReadAsync("first.txt", default);
        await using (var database = fixture.Database.CreateContext())
        {
            await database.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO documents (\"Id\", \"OwnerId\", \"RelativePath\", \"ContentHash\", \"IsEnabled\", \"AccessVersion\", \"CreatedAtUtc\") VALUES ({id}, {fixture.Owner.Id}, {"first.txt"}, {content.ContentHash}, {true}, {1L}, {DateTime.UtcNow})");
            await database.Database.MigrateAsync();
            var legacy = await database.Documents.SingleAsync();
            Assert.Null(legacy.FileName); Assert.Null(legacy.SizeBytes); Assert.Null(legacy.ModifiedAtUtc); Assert.Null(legacy.ExtractionKey);
            Assert.Empty(await database.DocumentFragments.ToArrayAsync());
            Assert.Equal(fixture.Owner.Id, legacy.OwnerId); Assert.Equal(content.ContentHash, legacy.ContentHash);
            await database.GetService<IMigrator>().MigrateAsync(Previous); // Empty metadata can be safely removed.
            await database.Database.MigrateAsync();
        }
        await fixture.EditAsync(service => service.RefreshAsync(fixture.Admin.Id, id, "legacy-refresh", default));
        await using var check = fixture.Database.CreateContext();
        await check.Database.MigrateAsync();
        Assert.Equal("first.txt", (await check.Documents.SingleAsync()).FileName);
        Assert.NotEmpty(await check.DocumentFragments.ToArrayAsync());
        // Exercise this older migration's own data-loss guard, after explicitly discarding only new test metadata.
        await check.Documents.ExecuteUpdateAsync(update => update.SetProperty(document => document.Extraction, (DocumentExtractionMetadata?)null));
        await check.DocumentFragments.ExecuteUpdateAsync(update => update.SetProperty(fragment => fragment.Origin, (DocumentFragmentOrigin?)null));
        // Remove only the isolated fixture's newer archive data to reach the older guard.
        await check.Database.ExecuteSqlRawAsync("DELETE FROM document_version_bytes");
        var error = await Assert.ThrowsAsync<PostgresException>(() => check.GetService<IMigrator>().MigrateAsync(Previous));
        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        Assert.Equal(8, (await check.Database.GetAppliedMigrationsAsync()).Count());
        await check.Database.MigrateAsync(); // Query today's model only after restoring its nullable columns.
        Assert.NotEmpty(await check.DocumentFragments.ToArrayAsync());
    }

    private sealed class Fixture(Database database, string root, BackendOptions options) : IAsyncDisposable
    {
        public Database Database { get; } = database;
        public string Root { get; } = root;
        public BackendOptions Options { get; } = options;
        public AppUser Admin { get; } = User("admin", "admin");
        public AppUser Owner { get; } = User("owner", "user");
        public AppUser Reader { get; } = User("reader", "user");
        public AppUser KnowledgeAdmin { get; } = User("knowledge", "knowledge_admin");
        public Guid SourceId { get; private set; }

        public static async Task<Fixture> CreateAsync(string? migration = null)
        {
            var root = Path.Combine(Path.GetTempPath(), "geo-ai-fragments-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var options = BackendOptions.Read(new ConfigurationBuilder().Build(), root) with { Storage = new(root, Path.Combine(root, "keys")) };
            var fixture = new Fixture(await Database.CreateAsync(), root, options);
            try
            {
                var text = string.Join(' ', Enumerable.Repeat("PRIVATE_DOCUMENT_TEXT", 300));
                await File.WriteAllTextAsync(Path.Combine(root, "first.txt"), text);
                await File.WriteAllTextAsync(Path.Combine(root, "copy.txt"), text);
                await using var database = fixture.Database.CreateContext();
                if (migration is null) await database.Database.MigrateAsync(); else await database.GetService<IMigrator>().MigrateAsync(migration);
                database.Users.AddRange(fixture.Admin, fixture.Owner, fixture.Reader, fixture.KnowledgeAdmin);
                await database.SaveChangesAsync();
                fixture.SourceId = (await new KnowledgeSourceService(new EfKnowledgeSourceStore(database)).SaveAsync(fixture.Admin.Id, null, "Источник", "", true, [fixture.KnowledgeAdmin.Id], [], "source-create", default)).Id;
                return fixture;
            }
            catch { await fixture.DisposeAsync(); throw; }
        }
        public DocumentCatalogService Service(ChatDbContext database) => new(new EfDocumentCatalogStore(database), new DocumentContentReader(Options, settings: TestDocumentLimits.Settings));
        public async Task<Document> RegisterAsync(string path, Guid[] sources)
        {
            await using var database = Database.CreateContext();
            return await Service(database).RegisterAsync(Admin.Id, Owner.Id, path, [Reader.Id], [], "register", default, sources);
        }
        public async Task EditAsync(Func<DocumentCatalogService, Task> edit)
        { await using var database = Database.CreateContext(); await edit(Service(database)); }
        private static AppUser User(string name, string role) => new() { Username = name, NormalizedUsername = name.ToUpperInvariant(), PasswordHash = "TEST_ONLY", Role = role };
        public async ValueTask DisposeAsync()
        {
            await Database.DisposeAsync();
            var resolved = Path.GetFullPath(Root);
            if (!resolved.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(resolved).StartsWith("geo-ai-fragments-", StringComparison.Ordinal)) throw new InvalidOperationException("Unexpected test directory.");
            Directory.Delete(resolved, recursive: true);
        }
    }
}
