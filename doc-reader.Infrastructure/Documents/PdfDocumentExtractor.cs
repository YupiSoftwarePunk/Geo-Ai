using doc_reader.Application.Models;
using UglyToad.PdfPig;
using PdfTextExtractor = UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor.ContentOrderTextExtractor;

namespace doc_reader.Infrastructure.Documents;

internal static class PdfDocumentExtractor
{
    internal const string Version = "pdf-text-v2";

    internal static DocumentExtractionResult Extract(ExtractionSource source, ReadOnlyMemory<byte> bytes, CancellationToken token)
    {
        using var stream = new MemoryStream(bytes.ToArray(), writable: false);
        using var pdf = PdfDocument.Open(stream);
        var segments = new List<ExtractionSegment>();
        var warnings = new List<ExtractionWarning>();
        foreach (var page in pdf.GetPages())
        {
            token.ThrowIfCancellationRequested();
            var text = PdfTextExtractor.GetText(page).ReplaceLineEndings("\n");
            if (!string.IsNullOrWhiteSpace(text)) segments.Add(new(segments.Count, text, page: page.Number));
            else if (page.NumberOfImages > 0) warnings.Add(new(ExtractionWarningCode.PossibleOcrRequired, Page: page.Number));
        }
        return new(source, Version, segments, warnings);
    }
}
