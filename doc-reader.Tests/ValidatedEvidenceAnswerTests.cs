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
            Assert.Equal(ValidatedEvidenceAnswer.NoEvidence, result.Answer);
            Assert.Empty(result.ChunkIds);
        }
    }
}
