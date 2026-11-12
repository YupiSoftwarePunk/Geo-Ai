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

    [Theory]
    [InlineData("Запасы: 10 т\nЗапасы: 10 ft")]
    [InlineData("Запасы: 10 м3\nЗапасы: 10 кг")]
    [InlineData("Содержание: 2 g/t\nСодержание: 2 %")]
    [InlineData("Запасы: 10 т\nЗапасы: 20 тонн")]
    public void HeterogeneousMeasurementsRequireClarification(string text)
    {
        var question = text.StartsWith("Содержание") ? "Каково содержание?" : "Каковы запасы?";
        Assert.Equal(GeologicalEvidenceGuard.Ambiguous, GeologicalEvidenceGuard.Check(question, [(Chunk, text)], [Reference()]));
    }

    [Theory]
    [InlineData("Запасы месторождения Альфа за 2023 год?", "Месторождение Бета, 2023: запасы 10 т")]
    [InlineData("Запасы месторождения Альфа за 2023 год?", "Месторождение Альфа, 2022: запасы 10 т")]
    [InlineData("Запасы месторождения Альфа за 2023 год?", "Месторождение Альфа, 2023\nЗапасы 10 т")]
    [InlineData("Запасы на этапе 2?", "На этапе 1 запасы 10 т")]
    [InlineData("Запасы золота?", "Запасы меди: 10 т")]
    [InlineData("Запасы за прошлый год?", "Запасы 2023: 10 т")]
    [InlineData("Каковы запасы в интервале 100–200 м?", "В интервале 200–300 м запасы 10 т")]
    public void MissingRequestedEntityPeriodOrIntervalFailsClosed(string question, string text)
    {
        Assert.Equal(GeologicalEvidenceGuard.Insufficient, GeologicalEvidenceGuard.Check(question, [(Chunk, text)], [Reference()]));
    }

    [Fact]
    public void EquivalentAliasesDoNotCreateConflict()
    {
        Assert.Null(GeologicalEvidenceGuard.Check("Каковы запасы?", [(Chunk, "Запасы: 10 т\nЗапасы: 10 тонн")], [Reference()]));
    }
}
