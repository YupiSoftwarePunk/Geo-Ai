using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.AI;
using Xunit;

namespace doc_reader.Tests;

public sealed class GeologicalEvidenceGuardTests
{
    private static readonly Guid Document = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid Chunk = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static DocumentFragmentReference Reference(int? page = 4) => new(Document, Chunk, null, 0, page, "Отчёт", new string('a', 64), null, null);

    [Theory]
    [InlineData("Каковы запасы?")]
    [InlineData("Какие координаты?")]
    [InlineData("Какой интервал глубины?")]
    public void MissingRequestedNumericalFactReturnsInsufficiency(string question)
    {
        var result = GeologicalEvidenceGuard.Check(question, [(Chunk, "Методика: проба исследована в лаборатории.")], [Reference()]);
        Assert.Equal(GeologicalEvidenceGuard.Insufficient, result);
    }

    [Fact]
    public void MissingPageOrMissingDocumentMetadataReturnsInsufficiency()
    {
        Assert.Equal(GeologicalEvidenceGuard.Insufficient,
            GeologicalEvidenceGuard.Check("Какая страница?", [(Chunk, "Отчёт")], [Reference(null)]));
        Assert.Equal(GeologicalEvidenceGuard.Insufficient,
            GeologicalEvidenceGuard.Check("Каковы запасы?", [(Chunk, "Запасы: 20 т")], []));
    }

    [Theory]
    [InlineData("Запасы: 10 т\nЗапасы: 20 т")]
    [InlineData("Запасы: 10 т\nЗапасы: 10 кг")]
    [InlineData("Запасы: 10")]
    public void ConflictingOrMissingUnitsRequireClarification(string text)
    {
        Assert.Equal(GeologicalEvidenceGuard.Ambiguous,
            GeologicalEvidenceGuard.Check("Каковы запасы?", [(Chunk, text)], [Reference()]));
    }

    [Fact]
    public void ValidLookingEvidenceIsNotItselfCertifiedAsCorrect()
    {
        Assert.Null(GeologicalEvidenceGuard.Check("Каковы запасы?", [(Chunk, "Запасы: 10 т")], [Reference()]));
    }

    [Fact]
    public void ConflictingGradeUnitsRequireClarification()
    {
        Assert.Equal(GeologicalEvidenceGuard.Ambiguous,
            GeologicalEvidenceGuard.Check("Какое содержание металла?", [(Chunk, "Содержание: 2 г/т\nСодержание: 2 %")], [Reference()]));
    }
}
