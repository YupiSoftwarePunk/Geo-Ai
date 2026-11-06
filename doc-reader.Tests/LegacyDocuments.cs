using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace doc_reader.Tests;

// Fixtures for pre-BE-11 schemas must not INSERT today's Extraction/Origin columns.
internal static class LegacyDocuments
{
    internal static async Task InsertAsync(ChatDbContext db, Document document)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO documents ("Id","OwnerId","RelativePath","ContentHash","FileName","MediaType","SizeBytes","ModifiedAtUtc","ExtractionKey","IsEnabled","AccessVersion","CreatedAtUtc")
            VALUES ({document.Id},{document.OwnerId},{document.RelativePath},{document.ContentHash},{document.FileName},{document.MediaType},
                {document.SizeBytes},{document.ModifiedAtUtc},{document.ExtractionKey},{document.IsEnabled},{document.AccessVersion},{document.CreatedAtUtc})
            """);
        foreach (var fragment in document.Fragments)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO document_fragments ("Id","DocumentId","Ordinal","Text","ContentHash","ExtractionKey","Page","Section")
                VALUES ({fragment.Id},{document.Id},{fragment.Ordinal},{fragment.Text},{fragment.ContentHash},{fragment.ExtractionKey},{fragment.Page},{fragment.Section})
                """);
        foreach (var access in document.Users) access.DocumentId = document.Id;
        foreach (var access in document.Groups) access.DocumentId = document.Id;
        foreach (var source in document.KnowledgeSources) source.DocumentId = document.Id;
        db.DocumentUserAccess.AddRange(document.Users); db.DocumentGroupAccess.AddRange(document.Groups);
        db.DocumentKnowledgeSources.AddRange(document.KnowledgeSources);
        await db.SaveChangesAsync();
    }
}
