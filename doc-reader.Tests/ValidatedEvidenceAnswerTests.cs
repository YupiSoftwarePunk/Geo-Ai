using System.Text.Json;
using doc_reader.Infrastructure.AI;
using Xunit;

namespace doc_reader.Tests;

public sealed class ValidatedEvidenceAnswerTests
{
    [Fact]
    public void ReturnsOnlyExactSuppliedEvidence()
    {
        var id = Guid.NewGuid();
        var output = JsonSerializer.Serialize(new { citations = new[] { new { chunkId = id, quote = "Порода — гранит." } }, answer = "выдуманный ответ" });
        var result = ValidatedEvidenceAnswer.Validate(output, [(id, "Пример. Порода — гранит. Конец.")]);
        Assert.Contains("Порода — гранит.", result.Answer);
        Assert.DoesNotContain("выдуманный", result.Answer);
        Assert.Contains(id, result.ChunkIds);
    }

    [Fact]
    public void RejectsUnknownFragmentAndInventedOrTruncatedQuote()
    {
        var id = Guid.NewGuid();
        var evidence = new[] { (id, "Разрешённый текст") };
        foreach (var output in new[]
        {
            JsonSerializer.Serialize(new { citations = new[] { new { chunkId = Guid.NewGuid(), quote = "Разрешённый текст" } } }),
            JsonSerializer.Serialize(new { citations = new[] { new { chunkId = id, quote = "Разрешённый текст и выдуманная часть" } } }),
            "не JSON"
        })
        {
            var result = ValidatedEvidenceAnswer.Validate(output, evidence);
            Assert.Equal(ValidatedEvidenceAnswer.Unverified, result.Answer);
            Assert.Empty(result.ChunkIds);
        }
    }

    [Fact]
    public void EmptyCitationsReportNoEvidence()
    {
        var result = ValidatedEvidenceAnswer.Validate("{\"citations\":[]}", [(Guid.NewGuid(), "Текст")]);
        Assert.Equal(ValidatedEvidenceAnswer.NoEvidence, result.Answer);
        Assert.Empty(result.ChunkIds);
    }

    [Fact]
    public void IdentifiesMixedVersionsOnlyForSameDocument()
    {
        var document = Guid.NewGuid();
        var first = new doc_reader.Domain.Entities.DocumentFragmentReference(document, Guid.NewGuid(), null, 0, null, null, "hash-a", "extract-a", null);
        var second = first with { ChunkId = Guid.NewGuid(), Ordinal = 1, ContentHash = "hash-b" };
        Assert.True(ValidatedEvidenceAnswer.HasConflictingVersions([first, second]));
        Assert.False(ValidatedEvidenceAnswer.HasConflictingVersions([first, second with { DocumentId = Guid.NewGuid() }]));
        Assert.False(ValidatedEvidenceAnswer.HasConflictingVersions([first, first with { ChunkId = Guid.NewGuid(), Ordinal = 1 }]));
    }

    [Fact]
    public void ReportedConflictDoesNotReturnQuotesOrSources()
    {
        var id = Guid.NewGuid();
        var output = JsonSerializer.Serialize(new { conflict = true, citations = new[] { new { chunkId = id, quote = "гранит" } } });
        var result = ValidatedEvidenceAnswer.Validate(output, [(id, "гранит")]);
        Assert.Equal(ValidatedEvidenceAnswer.ConflictingVersions, result.Answer);
        Assert.Empty(result.ChunkIds);
    }

    [Fact]
    public void MixedValidAndInventedCitationsAreRejectedTogether()
    {
        var id = Guid.NewGuid();
        var output = JsonSerializer.Serialize(new { citations = new[] { new { chunkId = id, quote = "гранит" }, new { chunkId = Guid.NewGuid(), quote = "руда" } } });
        var result = ValidatedEvidenceAnswer.Validate(output, [(id, "гранит"), (Guid.NewGuid(), "руда")]);
        Assert.Equal(ValidatedEvidenceAnswer.Unverified, result.Answer);
        Assert.Empty(result.ChunkIds);
    }
}
