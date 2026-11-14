using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using DocumentFormat.OpenXml.Packaging;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.AI;
using UglyToad.PdfPig;
using Xunit;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace doc_reader.Tests;

// These are real files with synthetic content, not pilot geological documents.
public sealed class GeologistSourceAcceptanceTests
{
    private static readonly string Root = Path.Combine(AppContext.BaseDirectory, "Fixtures", "RAG");

    [Fact]
    public void PassportQuoteBelongsToTheDeclaredHashedFileAndPage()
    {
        var (path, evidence) = ManifestEvidence("q-passport", "passport");
        var page = evidence["page"]!.GetValue<int>();
        var quote = evidence["quote"]!.GetValue<string>();
        Assert.Equal($"page:{page}", evidence["locator"]!.GetValue<string>());
        using var pdf = PdfDocument.Open(path);
        Assert.True(page > 0 && page <= pdf.NumberOfPages);
        var text = pdf.GetPage(page).Text;
        Assert.Contains(quote, text);
        Assert.False(ContainsOnPage(pdf, page + pdf.NumberOfPages, quote));
        Assert.False(ContainsOnPage(pdf, page, quote + " вымышленное продолжение"));

        var chunk = Guid.NewGuid();
        string Answer(Guid id, string claim) => JsonSerializer.Serialize(new { citations = new[] { new { chunkId = id, quote = claim } } });
        Assert.Contains(chunk, ValidatedEvidenceAnswer.Validate(Answer(chunk, quote), [(chunk, text)]).ChunkIds);
        Assert.Empty(ValidatedEvidenceAnswer.Validate(Answer(chunk, quote + " вымышленное продолжение"), [(chunk, text)]).ChunkIds);
        Assert.Empty(ValidatedEvidenceAnswer.Validate(Answer(Guid.NewGuid(), quote), [(chunk, text)]).ChunkIds);
    }

    [Fact]
    public void SpreadsheetGoldenEvidenceMatchesDeclaredSheetAndCells()
    {
        var (path, evidence) = ManifestEvidence("q-laboratory", "laboratory");
        Assert.Equal("Учебные данные!A2:C2; C2=17", evidence["locator"]!.GetValue<string>());
        using var workbook = SpreadsheetDocument.Open(path, false);
        var part = workbook.WorkbookPart!;
        var sheet = Assert.Single(part.Workbook!.Descendants<S.Sheet>(), item => item.Name!.Value == "Учебные данные");
        var worksheet = (WorksheetPart)part.GetPartById(sheet.Id!.Value!);
        string Cell(string address) => Assert.Single(worksheet.Worksheet!.Descendants<S.Cell>(), item => item.CellReference!.Value == address).InnerText;
        Assert.Equal(evidence["quote"]!.GetValue<string>(), Cell("A2"));
        Assert.Equal("17", Cell("C2"));
        Assert.DoesNotContain(worksheet.Worksheet!.Descendants<S.Cell>(), item => item.CellReference!.Value == "C3");
    }

    [Fact]
    public void MarkdownQuoteIsInTheExpectedSectionOfTheHashedFile()
    {
        var (path, evidence) = ManifestEvidence("q-procedure", "procedure");
        var lines = File.ReadAllLines(path);
        var heading = Assert.Single(lines, line => line.StartsWith("# ", StringComparison.Ordinal));
        Assert.Equal("# Синтетический порядок хранения — BE-28", heading);
        Assert.Contains(evidence["quote"]!.GetValue<string>(), lines);
        Assert.DoesNotContain("# Выдуманный раздел", lines);
        Assert.DoesNotContain("Учебный образец ОБ-12 хранится в контейнере К-9.", lines);
    }

    [Fact]
    public void ConflictingSeparateSourceChunksAndMissingValuesRequireClarification()
    {
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        DocumentFragmentReference Reference(Guid chunk) => new(Guid.NewGuid(), chunk, null, 0, 1, "Запасы", new string('a', 64), null, null);
        var refs = new[] { Reference(first), Reference(second) };
        Assert.Equal(GeologicalEvidenceGuard.Ambiguous, GeologicalEvidenceGuard.Check("Каковы запасы?",
            [(first, "Запасы: 10 т"), (second, "Запасы: 20 т")], refs));
        Assert.Equal(GeologicalEvidenceGuard.Ambiguous, GeologicalEvidenceGuard.Check("Каковы запасы?",
            [(first, "Запасы: 10 т"), (second, "Запасы: 10 кг")], refs));
        Assert.Equal(GeologicalEvidenceGuard.Insufficient, GeologicalEvidenceGuard.Check("Какие координаты?",
            [(first, "Координаты в источнике отсутствуют.")], refs));
        Assert.Null(GeologicalEvidenceGuard.Check("Каковы запасы?", [(first, "Запасы: 10 т")], refs));
    }

    private static bool ContainsOnPage(PdfDocument pdf, int page, string quote) =>
        page > 0 && page <= pdf.NumberOfPages && pdf.GetPage(page).Text.Contains(quote, StringComparison.Ordinal);

    private static (string Path, JsonNode Evidence) ManifestEvidence(string questionId, string documentId)
    {
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(Root, "manifest.json")))!;
        Assert.Equal("synthetic", manifest["origin"]!.GetValue<string>());
        var document = manifest["documents"]!.AsArray().Single(item => item!["id"]!.GetValue<string>() == documentId)!;
        var relative = document["path"]!.GetValue<string>();
        Assert.Equal(Path.GetFileName(relative), relative);
        var path = Path.Combine(Root, relative);
        Assert.Equal(document["sha256"]!.GetValue<string>(), Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))));
        var question = manifest["questions"]!.AsArray().Single(item => item!["id"]!.GetValue<string>() == questionId)!;
        var evidence = question["evidence"]!.AsArray().First(item => item!["documentId"]!.GetValue<string>() == documentId)!;
        Assert.Equal(document["version"]!.GetValue<string>(), evidence["version"]!.GetValue<string>());
        return (path, evidence);
    }
}
