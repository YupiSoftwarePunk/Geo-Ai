using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Documents;
using doc_reader.Infrastructure.Persistence;
using doc_reader.Application.Services;
using doc_reader.Application.Exceptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresDocumentExtractionTests
{
    private const string Previous = "20261104093046_MessageFragmentProvenance";

    [PostgreSqlFact]
    public async Task StructuredSpreadsheetPersistsWithDocumentAndRequiresCurrentAccess()
    {
        await using var isolated = await Database.CreateAsync();
        var root = Path.Combine(AppContext.BaseDirectory, "Fixtures", "RAG");
        var parser = new XlsxSpreadsheetExtractor(new XlsxExtractionOptions
        {
            MaxBytes = 1000000,
            MaxUncompressedBytes = 10000000,
            MaxArchiveEntries = 100,
            MaxSheets = 20,
            MaxRows = 1000,
            MaxColumns = 100,
            MaxCells = 10000
        });
        var reader = new DocumentContentReader(DocumentExtractionIntegrationTests.Options(root),
            extractor: new DocumentTextExtractor(DocumentExtractionIntegrationTests.ArchiveLimits, spreadsheets: [parser]), settings: TestDocumentLimits.Settings);
        var snapshot = await reader.ReadAsync("laboratory.xlsx", default);
        var owner = new AppUser { Username = "owner", NormalizedUsername = "OWNER", PasswordHash = "hash", Role = "user" };
        var other = new AppUser { Username = "reader", NormalizedUsername = "READER", PasswordHash = "hash", Role = "user" };
        var document = new Document { OwnerId = owner.Id, RelativePath = "laboratory.xlsx" };
        snapshot.ApplyTo(document);
        document.Users.Add(new DocumentUserAccess { UserId = other.Id });
        await using (var db = isolated.CreateContext())
        {
            await db.Database.MigrateAsync();
            db.Users.AddRange(owner, other); db.Documents.Add(document); await db.SaveChangesAsync();
        }
        await using (var db = isolated.CreateContext())
        {
            await db.Database.MigrateAsync();
            var service = new DocumentCatalogService(new EfDocumentCatalogStore(db), reader);
            var result = await service.ReadSpreadsheetAsync(other.Id, document.Id, default);
            Assert.Equal("17", result!.Value.GetProperty("Tables")[0].GetProperty("Rows")[1].GetProperty("Cells")[1].GetProperty("RawValue").GetString());
            await db.DocumentUserAccess.Where(item => item.DocumentId == document.Id && item.UserId == other.Id).ExecuteDeleteAsync();
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => service.ReadSpreadsheetAsync(other.Id, document.Id, default));
            Assert.NotNull(await service.ReadSpreadsheetAsync(owner.Id, document.Id, default));
            var error = await Assert.ThrowsAsync<PostgresException>(() => db.GetService<IMigrator>().MigrateAsync("20261108100454_PdfOcrWarning"));
            Assert.Equal("23514", error.SqlState);
        }
    }

    [PostgreSqlFact]
    public async Task RealDocxSectionsAndTableCoordinatesSurviveCatalogPersistence()
    {
        await using var isolated = await Database.CreateAsync();
        var root = Directory.CreateTempSubdirectory("geo-ai-word-db-");
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(root.FullName, "sample.docx"), WordDocumentExtractorTests.BuildDocument());
            var snapshot = await new DocumentContentReader(DocumentExtractionIntegrationTests.Options(root.FullName), settings: TestDocumentLimits.Settings).ReadAsync("sample.docx", default);
            var user = new AppUser { Username = "owner", NormalizedUsername = "OWNER", PasswordHash = "synthetic-hash", Role = "user" };
            var document = new Document { OwnerId = user.Id, RelativePath = "sample.docx" };
            snapshot.ApplyTo(document);
            await using (var db = isolated.CreateContext())
            {
                await db.Database.MigrateAsync(); db.Users.Add(user); db.Documents.Add(document); await db.SaveChangesAsync();
            }
            await using (var db = isolated.CreateContext())
            {
                var saved = await db.Documents.SingleAsync(); Assert.Equal("docx-structure-v1", saved.Extraction!.ExtractorVersion);
                var fragments = await db.DocumentFragments.OrderBy(f => f.Ordinal).ToArrayAsync();
                var table = Assert.Single(fragments, f => f.Text == "Лево\t\tПраво");
                Assert.Equal(new[] { "Введение", "Керн" }, table.Origin!.SectionPath);
                Assert.Equal("table-1", table.Origin.Table!.TableId);
                Assert.Equal(1, table.Origin.Table.StartRow); Assert.Equal(3, table.Origin.Table.EndColumn);
                Assert.Null(table.Page);
                Assert.Equal(snapshot.Fragments.Select(f => f.Text), fragments.Select(f => f.Text));
            }
        }
        finally { root.Delete(true); }
    }

    [PostgreSqlFact]
    public async Task UpgradePreservesLegacyIdsAndRefreshPersistsMarkdownOriginsAcrossContextsAndGuardsDown()
    {
        await using var isolated = await Database.CreateAsync();
        var root = Directory.CreateTempSubdirectory("geo-ai-extraction-db-");
        var owner = new AppUser { Username = "owner", NormalizedUsername = "OWNER", PasswordHash = "synthetic-hash", Role = "user" };
        var documentId = Guid.NewGuid(); var fragmentId = Guid.NewGuid();
        var hash = new string('a', 64); var key = new string('b', 64);
        try
        {
            await using (var db = isolated.CreateContext())
            {
                await db.GetService<IMigrator>().MigrateAsync(Previous);
                db.Users.Add(owner); await db.SaveChangesAsync();
                await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO documents (\"Id\",\"OwnerId\",\"RelativePath\",\"ContentHash\",\"ExtractionKey\",\"IsEnabled\",\"AccessVersion\",\"CreatedAtUtc\") VALUES ({documentId},{owner.Id},{"file.md"},{hash},{key},true,1,{DateTime.UtcNow})");
                await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO document_fragments (\"Id\",\"DocumentId\",\"Ordinal\",\"Text\",\"ContentHash\",\"ExtractionKey\",\"Page\",\"Section\") VALUES ({fragmentId},{documentId},0,{"legacy-text"},{hash},{key},3,{"legacy-section"})");
                await db.Database.MigrateAsync(); await db.Database.MigrateAsync();
                Assert.Null((await db.Documents.SingleAsync()).Extraction);
                var legacy = await db.DocumentFragments.SingleAsync();
                Assert.Equal(fragmentId, legacy.Id); Assert.Equal(3, legacy.Page); Assert.Equal("legacy-section", legacy.Section); Assert.Null(legacy.Origin);
            }
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "file.md"), "# Геология\n\n## Керн\nДлинное описание проб с подтверждениями и анализами.");
            var snapshot = await new DocumentContentReader(DocumentExtractionIntegrationTests.Options(root.FullName), settings: TestDocumentLimits.Settings).ReadAsync("file.md", default);
            Guid[] ids;
            await using (var db = isolated.CreateContext())
            {
                var document = await db.Documents.SingleAsync();
                await db.DocumentFragments.ExecuteDeleteAsync();
                snapshot.ApplyTo(document); db.DocumentFragments.AddRange(document.Fragments);
                await db.SaveChangesAsync();
                ids = document.Fragments.OrderBy(f => f.Ordinal).Select(f => f.Id).ToArray();
            }
            await using (var db = isolated.CreateContext())
            {
                await db.Database.MigrateAsync();
                Assert.Equal(snapshot.Extraction!.ExtractorVersion, (await db.Documents.SingleAsync()).Extraction!.ExtractorVersion);
                var fragments = await db.DocumentFragments.OrderBy(f => f.Ordinal).ToArrayAsync();
                Assert.Equal(ids, fragments.Select(f => f.Id));
                Assert.Equal(new[] { "Геология", "Керн" }, fragments[^1].Origin!.SectionPath);
                Assert.Equal(2, fragments[^1].Origin!.SegmentOrdinal);
                var error = await Assert.ThrowsAsync<PostgresException>(() => db.GetService<IMigrator>().MigrateAsync(Previous));
                Assert.Equal("23514", error.SqlState);
                Assert.Equal(14, (await db.Database.GetAppliedMigrationsAsync()).Count());
            }
            await using (var db = isolated.CreateContext())
            {
                Assert.Equal(ids, await db.DocumentFragments.OrderBy(f => f.Ordinal).Select(f => f.Id).ToArrayAsync());
                await db.Documents.ExecuteUpdateAsync(u => u.SetProperty(d => d.Extraction, (DocumentExtractionMetadata?)null));
                await db.DocumentFragments.ExecuteUpdateAsync(u => u.SetProperty(f => f.Origin, (DocumentFragmentOrigin?)null));
                await db.GetService<IMigrator>().MigrateAsync(Previous);
                await db.Database.MigrateAsync();
                Assert.Null((await db.Documents.SingleAsync()).Extraction);
                Assert.All(await db.DocumentFragments.ToArrayAsync(), fragment => Assert.Null(fragment.Origin));
                Assert.Single(await db.Users.ToArrayAsync());
            }
        }
        finally { root.Delete(true); }
    }

    [PostgreSqlFact]
    public async Task DiagnosticsTableCoordinatesAndNestedCollectionChangesRoundTripWithoutRawFilePaths()
    {
        await using var isolated = await Database.CreateAsync();
        var user = new AppUser { Username = "owner", NormalizedUsername = "OWNER", PasswordHash = "synthetic-hash", Role = "user" };
        var document = new Document
        {
            OwnerId = user.Id,
            RelativePath = "table.xlsx",
            ContentHash = new string('a', 64),
            ExtractionKey = new string('b', 64),
            Extraction = new("synthetic-table-v1", "SucceededWithWarnings", [new("UnsupportedElement", 0)], [])
        };
        var fragment = new DocumentFragment
        {
            Id = Guid.NewGuid(),
            DocumentId = document.Id,
            Text = "Проба\t17",
            ContentHash = document.ContentHash,
            ExtractionKey = document.ExtractionKey,
            Origin = new(0, "Table", ["Раздел"], null, new("table-1", "Лист", 2, 4, 1, 3))
        };
        await using (var db = isolated.CreateContext())
        {
            await db.Database.MigrateAsync(); db.Users.Add(user); db.Documents.Add(document); db.DocumentFragments.Add(fragment); await db.SaveChangesAsync();
        }
        await using (var db = isolated.CreateContext())
        {
            var saved = await db.Documents.SingleAsync();
            Assert.Equal(new DocumentExtractionDiagnostic("UnsupportedElement", 0), Assert.Single(saved.Extraction!.Warnings));
            Assert.Empty(saved.Extraction.Errors);
            var part = await db.DocumentFragments.SingleAsync(); Assert.Equal(fragment.Origin!.Table, part.Origin!.Table);
            // Verify EF's deep snapshot comparer, rather than just JSON serialization on an inserted row.
            saved.Extraction.Warnings[0] = new("MissingLocationMetadata", 0);
            part.Origin.SectionPath[0] = "Изменённый раздел";
            await db.SaveChangesAsync();
        }
        await using (var db = isolated.CreateContext())
        {
            Assert.Equal("MissingLocationMetadata", (await db.Documents.SingleAsync()).Extraction!.Warnings[0].Code);
            Assert.Equal("Изменённый раздел", (await db.DocumentFragments.SingleAsync()).Origin!.SectionPath[0]);
        }
        await isolated.AssertDatabaseErrorAsync(async db =>
        {
            await db.Database.ExecuteSqlRawAsync("UPDATE documents SET \"Extraction\" = '[]'::jsonb");
        }, "23514");
    }
}
