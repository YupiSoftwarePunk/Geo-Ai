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
    public void JsonCodeFenceIsAcceptedWithoutAllowingSurroundingProse()
    {
        var id = Guid.NewGuid();
        var json = JsonSerializer.Serialize(new { conflict = false, citations = new[] { new { chunkId = id, quote = "гранит" } } });
        var evidence = new[] { (id, "Порода — гранит.") };
        Assert.Contains(id, ValidatedEvidenceAnswer.Validate("```json\n" + json + "\n```", evidence).ChunkIds);
        Assert.Empty(ValidatedEvidenceAnswer.Validate("текст до JSON " + json, evidence).ChunkIds);
    }

    [Fact]
    public void MultipleQuotesFromOneFragmentRemainVerified()
    {
        var id = Guid.NewGuid();
        var json = JsonSerializer.Serialize(new { citations = new[] { new { chunkId = id, quote = "гранит" }, new { chunkId = id, quote = "доломит" } } });
        var result = ValidatedEvidenceAnswer.Validate(json, [(id, "гранит и доломит")]);
        Assert.Contains("гранит", result.Answer);
        Assert.Contains("доломит", result.Answer);
        Assert.Single(result.ChunkIds);
    }

    [Fact]
    public void RelevanceContextKeepsHeaderAndEachQuotedLine()
    {
        var text = "Проба;плотность;единица\n" + new string('x', 2000) + "\nПР-03;2.65;г/см3\nПР-04;2.70;г/см3";
        var compact = ValidatedEvidenceAnswer.RelevanceContext(text, ["ПР-03;2.65;г/см3", "ПР-04;2.70;г/см3"]);
        Assert.Contains("Проба;плотность;единица", compact);
        Assert.Contains("ПР-03;2.65;г/см3", compact);
        Assert.Contains("ПР-04;2.70;г/см3", compact);
        Assert.DoesNotContain(new string('x', 2000), compact);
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

    [Fact]
    public void ExplicitFamilyWithDistinctContentWarnsOnlyWhenSelected()
    {
        var family = Guid.NewGuid();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var selected = new doc_reader.Domain.Entities.DocumentFragmentReference(first, Guid.NewGuid(), null, 0, null, null, "a", null, null);
        doc_reader.Application.Models.SourceDocument[] documents =
        [
            new("a.txt", "first", first, "a", VersionFamilyId: family),
            new("b.txt", "second", second, "b", VersionFamilyId: family)
        ];
        Assert.True(ValidatedEvidenceAnswer.HasConflictingFamilies(documents, [selected]));
        Assert.False(ValidatedEvidenceAnswer.HasConflictingFamilies(documents, []));
        Assert.False(ValidatedEvidenceAnswer.HasConflictingFamilies([documents[0], documents[1] with { VersionFamilyId = Guid.NewGuid() }], [selected]));
        Assert.False(ValidatedEvidenceAnswer.HasConflictingFamilies([documents[0], documents[1] with { ContentHash = "a" }], [selected]));
    }
}
