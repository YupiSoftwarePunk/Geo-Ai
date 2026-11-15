using doc_reader.Application.Models;
using doc_reader.Infrastructure.Documents;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Writer;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using Xunit;

namespace doc_reader.Tests;

public sealed class PdfOcrDetectionTests
{
    [Fact]
    public async Task PdfInputSliceDoesNotReadSurroundingBytes()
    {
        var pdf = BuildPdf(true, false);
        var padded = new byte[pdf.Length + 8];
        pdf.CopyTo(padded, 4);
        var source = new ExtractionSource("id", "slice.pdf", "application/pdf", new string('a', 64));
        var result = await new DocumentTextExtractor(new doc_reader.Infrastructure.Configuration.DocumentExtractionOptions
        { MaxPdfStackDepth = 100 }).ExtractAsync(source, padded.AsMemory(4, pdf.Length), default);
        Assert.Contains(result.Segments, segment => segment.Text.Contains("TEXT_PAGE"));
    }

    [Fact]
    public async Task TextBeyondConfiguredCharacterLimitIsNotReturned()
    {
        var source = new ExtractionSource("id", "text.pdf", "application/pdf", new string('a', 64));
        var result = await new DocumentTextExtractor(new doc_reader.Infrastructure.Configuration.DocumentExtractionOptions(MaxCharacters: 1))
            .ExtractAsync(source, BuildPdf(true, false), default);
        Assert.Contains(result.Errors, error => error.Code == ExtractionErrorCode.LimitExceeded);
        Assert.Empty(result.Segments);
    }

    internal static byte[] BuildPdf(bool text, bool image, bool blankPage = false)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        if (blankPage) builder.AddPage(200, 200);
        if (text) builder.AddPage(200, 200).AddText("TEXT_PAGE", 12, new PdfPoint(20, 100), font);
        if (image)
        {
            var jpeg = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "RAG", "ocr-synthetic.jpg"));
            builder.AddPage(200, 200).AddJpeg(jpeg, new PdfRectangle(10, 10, 180, 180));
        }
        return builder.Build();
    }

    internal static byte[] ImageWithText()
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var page = builder.AddPage(200, 200);
        page.AddJpeg(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "RAG", "ocr-synthetic.jpg")), new PdfRectangle(10, 10, 180, 180));
        page.AddText("TEXT_LAYER", 12, new PdfPoint(20, 100), font);
        return builder.Build();
    }

    private static Task<DocumentExtractionResult> Extract(byte[] bytes, CancellationToken token = default) => new DocumentTextExtractor().ExtractAsync(
        new("id", "scan.pdf", "application/pdf", new string('a', 64)), bytes, token);

    [Fact]
    public async Task ImageOnlyAndEmptyPageAreDistinguishedWithoutGuessingScannedStatus()
    {
        var blank = await Extract(BuildPdf(false, false, blankPage: true));
        Assert.Equal(ExtractionOutcome.Empty, blank.Outcome); Assert.Empty(blank.Warnings); Assert.False(blank.CanIndex);
        var image = await Extract(BuildPdf(false, true));
        Assert.Equal(ExtractionOutcome.Empty, image.Outcome); Assert.False(image.CanIndex);
        var warning = Assert.Single(image.Warnings);
        Assert.Equal(ExtractionWarningCode.PossibleOcrRequired, warning.Code); Assert.Equal(1, warning.Page);
        Assert.Null(warning.SegmentOrdinal);
    }

    [Fact]
    public async Task MixedPagesReportOnlyImagesWithoutTextAndPreservePhysicalPage()
    {
        var mixed = await Extract(BuildPdf(true, true, blankPage: true));
        Assert.Equal(ExtractionOutcome.SucceededWithWarnings, mixed.Outcome); Assert.True(mixed.CanIndex);
        Assert.Equal(2, Assert.Single(mixed.Segments).Page);
        Assert.Equal(3, Assert.Single(mixed.Warnings).Page);
        var withLayer = await Extract(ImageWithText());
        Assert.Equal(ExtractionOutcome.Succeeded, withLayer.Outcome); Assert.Empty(withLayer.Warnings);
    }

    [Fact]
    public async Task SyntheticScannedTextImageIsFlaggedWithoutInventingExtractedText()
    {
        var builder = new PdfDocumentBuilder();
        var bytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "RAG", "ocr-scanned-synthetic.jpg"));
        builder.AddPage(640, 160).AddJpeg(bytes, new PdfRectangle(0, 0, 640, 160));
        var result = await Extract(builder.Build());
        Assert.Equal(ExtractionOutcome.Empty, result.Outcome);
        Assert.Empty(result.Segments);
        Assert.Equal(ExtractionWarningCode.PossibleOcrRequired, Assert.Single(result.Warnings).Code);
        Assert.False(result.CanIndex);
    }

    [Fact]
    public async Task CorruptFileAndCancellationAreNotMisclassifiedAsScan()
    {
        var result = await Extract([1, 2, 3]);
        Assert.Equal(ExtractionErrorCode.CorruptFile, Assert.Single(result.Errors).Code); Assert.Empty(result.Warnings);
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Extract(BuildPdf(true, false), cancellation.Token));
    }

    [Fact]
    public async Task LongPdfPreservesPhysicalPagesAcrossManyEmptyPages()
    {
        // Fixture size is a test scenario, not a deployment limit or SLA.
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        for (var number = 1; number <= 120; number++)
        {
            var page = builder.AddPage(200, 200);
            if (number is 1 or 60 or 120) page.AddText("PAGE_" + number, 12, new PdfPoint(20, 100), font);
        }
        var result = await Extract(builder.Build());
        Assert.Equal(ExtractionOutcome.Succeeded, result.Outcome);
        Assert.Empty(result.Warnings);
        Assert.Equal(new int?[] { 1, 60, 120 }, result.Segments.Select(segment => segment.Page));
        Assert.Equal(new[] { 0, 1, 2 }, result.Segments.Select(segment => segment.Ordinal));
        Assert.Contains("PAGE_120", result.Segments[^1].Text);
    }
}
