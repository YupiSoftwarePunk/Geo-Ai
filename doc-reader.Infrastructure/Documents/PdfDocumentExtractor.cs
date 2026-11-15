using doc_reader.Application.Models;
using UglyToad.PdfPig;
using PdfTextExtractor = UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor.ContentOrderTextExtractor;

namespace doc_reader.Infrastructure.Documents;

internal static class PdfDocumentExtractor
{
    internal const string Version = "pdf-text-v2";

    internal static DocumentExtractionResult Extract(ExtractionSource source, ReadOnlyMemory<byte> bytes, CancellationToken token,
        int? maxCharacters = null, int? maxSegments = null, int? maxStackDepth = null, int? maxPages = null)
    {
        var parsing = new ParsingOptions();
        if (maxStackDepth.HasValue) parsing.MaxStackDepth = maxStackDepth.Value;
        using var pdf = PdfDocument.Open(bytes, parsing);
        if (maxPages.HasValue && pdf.NumberOfPages > maxPages.Value) throw new ExtractionLimitExceededException();
        var segments = new List<ExtractionSegment>();
        var warnings = new List<ExtractionWarning>();
        long characters = 0;
        foreach (var page in pdf.GetPages())
        {
            token.ThrowIfCancellationRequested();
            var text = PdfTextExtractor.GetText(page).ReplaceLineEndings("\n");
            if (!string.IsNullOrWhiteSpace(text))
            {
                if (maxSegments.HasValue && segments.Count >= maxSegments.Value ||
                    maxCharacters.HasValue && text.Length > maxCharacters.Value - characters)
                    throw new ExtractionLimitExceededException();
                characters += text.Length;
                segments.Add(new(segments.Count, text, page: page.Number));
            }
            else if (page.NumberOfImages > 0) warnings.Add(new(ExtractionWarningCode.PossibleOcrRequired, Page: page.Number));
        }
        return new(source, Version, segments, warnings);
    }
}
