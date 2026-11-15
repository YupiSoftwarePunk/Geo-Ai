using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using doc_reader.Application.Models;
using doc_reader.Infrastructure.Documents;
using Microsoft.Extensions.Configuration;
using doc_reader.Infrastructure.Configuration;
using W = DocumentFormat.OpenXml.Wordprocessing;
using Xunit;

namespace doc_reader.Tests;

public sealed class WordDocumentExtractorTests
{
    [Fact]
    public async Task StructuralOutputStopsWhenConfiguredSegmentOrCharacterLimitIsExceeded()
    {
        var source = new ExtractionSource("id", "sample.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", new string('a', 64));
        foreach (var limits in new[]
        {
            DocumentExtractionIntegrationTests.ArchiveLimits with { MaxSegments = 1 },
            DocumentExtractionIntegrationTests.ArchiveLimits with { MaxCharacters = 2 }
        })
        {
            var result = await new DocumentTextExtractor(limits).ExtractAsync(source, BuildDocument(), default);
            Assert.Contains(result.Errors, error => error.Code == ExtractionErrorCode.LimitExceeded);
            Assert.Empty(result.Segments);
        }
    }

    [Fact]
    public void TableChunkingRetainsLeadingAndTrailingEmptyCells()
    {
        Assert.Equal("\tзначение\t", Assert.Single(DocumentTextSplitter.Split("\tзначение\t", 100, 0, preserveEdgeTabs: true)));
        Assert.Empty(DocumentTextSplitter.Split("\t\t", 100, 0, preserveEdgeTabs: true));
    }

    [Fact]
    public async Task StructuralHeadingsInheritedStylesAndTablesReachCatalogInOrder()
    {
        var bytes = BuildDocument();
        var root = Directory.CreateTempSubdirectory("geo-ai-word-");
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(root.FullName, "sample.docx"), bytes);
            var options = BackendOptions.Read(new ConfigurationBuilder().Build(), root.FullName) with { Storage = new(root.FullName, root.FullName), Extraction = DocumentExtractionIntegrationTests.ArchiveLimits };
            var snapshot = await new DocumentContentReader(options, settings: TestDocumentLimits.Settings).ReadAsync("sample.docx", default);
            Assert.Equal("docx-structure-v1", snapshot.Extraction!.ExtractorVersion);
            Assert.All(snapshot.Fragments, fragment => Assert.Null(fragment.Page));
            Assert.Equal(new[] { "Введение", "Керн", "До таблицы", "Лево\t\tПраво", "Вложенный", "\t\tПосле вложенной", "После таблицы", "Следующий", "Обычный" },
                snapshot.Fragments.Select(fragment => fragment.Text));
            Assert.Equal(new[] { "Введение", "Керн" }, snapshot.Fragments[2].Origin!.SectionPath);
            Assert.Equal("Heading", snapshot.Fragments[1].Origin!.Kind);
            Assert.Equal(2, snapshot.Fragments[1].Origin!.HeadingLevel);
            var row = snapshot.Fragments[3].Origin!;
            Assert.Equal("Table", row.Kind);
            Assert.Equal("table-1", row.Table!.TableId);
            Assert.Equal(1, row.Table.StartRow); Assert.Equal(3, row.Table.EndColumn);
            Assert.Equal("table-2", snapshot.Fragments[4].Origin!.Table!.TableId);
            Assert.Equal(new[] { "Следующий" }, snapshot.Fragments[^1].Origin!.SectionPath);
            Assert.Equal("Text", snapshot.Fragments[^1].Origin!.Kind);
            var again = await new DocumentContentReader(options, settings: TestDocumentLimits.Settings).ReadAsync("sample.docx", default);
            Assert.Equal(snapshot.ExtractionKey, again.ExtractionKey);
            var document = new doc_reader.Domain.Entities.Document(); snapshot.ApplyTo(document);
            var ids = document.Fragments.Select(fragment => fragment.Id).ToArray();
            again.ApplyTo(document); Assert.Equal(ids, document.Fragments.Select(fragment => fragment.Id));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task MergedCellsWarnAndDoNotInventGridCoordinates()
    {
        using var stream = new MemoryStream();
        using (var document = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            var cell = new W.TableCell(new W.TableCellProperties(new W.GridSpan { Val = 2 }), Paragraph("Объединено"));
            document.AddMainDocumentPart().Document = new W.Document(new W.Body(new W.Table(new W.TableRow(cell))));
        }
        var result = await Extract(stream.ToArray());
        Assert.Equal(ExtractionOutcome.SucceededWithWarnings, result.Outcome);
        Assert.Equal(ExtractionWarningCode.UnsupportedElement, Assert.Single(result.Warnings).Code);
        var location = Assert.Single(result.Segments).Table!;
        Assert.Equal("table-1", location.TableId);
        Assert.Null(location.StartRow); Assert.Null(location.StartColumn); Assert.Null(location.EndColumn);
    }

    [Fact]
    public async Task UnsupportedContentControlInsideCellProducesWarning()
    {
        using var stream = new MemoryStream();
        using (var document = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            var control = new W.SdtBlock(new W.SdtContentBlock(Paragraph("Вложенный блок")));
            document.AddMainDocumentPart().Document = new W.Document(new W.Body(
                new W.Table(new W.TableRow(new W.TableCell(Paragraph("Текст"), control)))));
        }
        var result = await Extract(stream.ToArray());
        Assert.Equal(ExtractionOutcome.SucceededWithWarnings, result.Outcome);
        Assert.Equal(ExtractionWarningCode.UnsupportedElement, Assert.Single(result.Warnings).Code);
    }

    [Fact]
    public async Task InvalidEmptyAndCancelledDocumentsHaveSafeOutcomes()
    {
        var corrupt = await Extract([1, 2, 3]);
        Assert.Equal(ExtractionOutcome.Failed, corrupt.Outcome);
        Assert.Equal(ExtractionErrorCode.CorruptFile, Assert.Single(corrupt.Errors).Code);
        using var stream = new MemoryStream();
        using (var document = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
            document.AddMainDocumentPart().Document = new W.Document(new W.Body());
        var empty = await Extract(stream.ToArray());
        Assert.Equal(ExtractionOutcome.Empty, empty.Outcome); Assert.False(empty.CanIndex);
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Extract(stream.ToArray(), cancellation.Token));
    }

    private static Task<DocumentExtractionResult> Extract(byte[] bytes, CancellationToken token = default) => new DocumentTextExtractor(DocumentExtractionIntegrationTests.ArchiveLimits).ExtractAsync(
        new("document", "sample.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", new string('a', 64)), bytes, token);

    private static W.Paragraph Paragraph(string text, string? style = null, int? outline = null)
    {
        var paragraph = new W.Paragraph(new W.Run(new W.Text(text)));
        if (style is not null || outline is not null)
        {
            var properties = new W.ParagraphProperties();
            if (style is not null) properties.Append(new W.ParagraphStyleId { Val = style });
            if (outline is not null) properties.Append(new W.OutlineLevel { Val = outline.Value });
            paragraph.PrependChild(properties);
        }
        return paragraph;
    }

    internal static byte[] BuildDocument()
    {
        using var stream = new MemoryStream();
        using (var document = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            var part = document.AddMainDocumentPart();
            part.AddNewPart<StyleDefinitionsPart>().Styles = new W.Styles(
                new W.Style(new W.StyleParagraphProperties(new W.OutlineLevel { Val = 1 })) { Type = W.StyleValues.Paragraph, StyleId = "parent" },
                new W.Style(new W.BasedOn { Val = "parent" }) { Type = W.StyleValues.Paragraph, StyleId = "child" });
            var nested = new W.Table(new W.TableRow(new W.TableCell(Paragraph("Вложенный"))));
            var table = new W.Table(new W.TableRow(new W.TableCell(Paragraph("Лево")), new W.TableCell(Paragraph("")),
                new W.TableCell(Paragraph("Право"), nested, Paragraph("После вложенной"))));
            part.Document = new W.Document(new W.Body(Paragraph("Введение", "Heading1"), Paragraph("Керн", "child"),
                Paragraph("До таблицы"), table, Paragraph("После таблицы"), Paragraph("Следующий", outline: 0),
                Paragraph("Обычный", "Heading1", outline: 9)));
        }
        return stream.ToArray();
    }
}
