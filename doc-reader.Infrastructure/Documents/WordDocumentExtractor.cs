using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using doc_reader.Application.Models;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace doc_reader.Infrastructure.Documents;

// Extracts the main document body in structural order; layout-dependent page numbers are unknown.
internal static class WordDocumentExtractor
{
    internal const string Version = "docx-structure-v1";

    internal static DocumentExtractionResult Extract(ExtractionSource source, ReadOnlyMemory<byte> bytes, CancellationToken token, long maxCharactersInPart)
    {
        using var stream = new MemoryStream(bytes.ToArray(), writable: false);
        using var package = WordprocessingDocument.Open(stream, false, new OpenSettings { MaxCharactersInPart = maxCharactersInPart });
        var part = package.MainDocumentPart ?? throw new InvalidDataException("DOCX has no main document part.");
        var body = part.Document?.Body ?? throw new InvalidDataException("DOCX has no document body.");
        var styles = (part.StyleDefinitionsPart?.Styles?.Elements<W.Style>() ?? []).Where(s => s.StyleId?.Value is not null)
            .GroupBy(s => s.StyleId!.Value!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var segments = new List<ExtractionSegment>();
        var warnings = new List<ExtractionWarning>();
        var headings = new List<(int Level, string Text)>();
        var tableNumber = 0;

        string[] Path() => headings.Select(item => item.Text).ToArray();
        void WarnUnsupported()
        {
            if (warnings.All(w => w.Code != ExtractionWarningCode.UnsupportedElement))
                warnings.Add(new(ExtractionWarningCode.UnsupportedElement));
        }

        void AddParagraph(W.Paragraph paragraph)
        {
            token.ThrowIfCancellationRequested();
            var text = ReadParagraph(paragraph).ReplaceLineEndings("\n");
            if (string.IsNullOrWhiteSpace(text)) return;
            var level = HeadingLevel(paragraph, styles);
            if (level is not null)
            {
                headings.RemoveAll(item => item.Level >= level.Value);
                headings.Add((level.Value, text.Trim()));
                segments.Add(new(segments.Count, text, ExtractionSegmentKind.Heading, sectionPath: Path(), headingLevel: level));
            }
            else segments.Add(new(segments.Count, text, sectionPath: Path()));
        }

        void AddTable(W.Table table)
        {
            token.ThrowIfCancellationRequested();
            var id = "table-" + (++tableNumber).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var rowNumber = 0;
            foreach (var row in table.Elements<W.TableRow>())
            {
                token.ThrowIfCancellationRequested();
                rowNumber++;
                var cells = row.Elements<W.TableCell>().ToArray();
                var values = new string[cells.Length];
                Array.Fill(values, "");
                var merged = cells.Any(cell => cell.TableCellProperties?.GetFirstChild<W.GridSpan>() is not null ||
                    cell.TableCellProperties?.GetFirstChild<W.VerticalMerge>() is not null ||
                    cell.TableCellProperties?.GetFirstChild<W.HorizontalMerge>() is not null) ||
                    row.TableRowProperties?.GetFirstChild<W.GridBefore>() is not null || row.TableRowProperties?.GetFirstChild<W.GridAfter>() is not null;
                if (merged) WarnUnsupported();
                void FlushRow()
                {
                    var text = string.Join('\t', values);
                    if (!string.IsNullOrWhiteSpace(text))
                        segments.Add(new(segments.Count, text, ExtractionSegmentKind.Table, sectionPath: Path(),
                            table: merged ? new(id) : new(id, startRow: rowNumber, endRow: rowNumber, startColumn: 1, endColumn: cells.Length)));
                    Array.Fill(values, "");
                }
                for (var column = 0; column < cells.Length; column++)
                {
                    foreach (var block in cells[column].ChildElements)
                    {
                        token.ThrowIfCancellationRequested();
                        if (block is W.Paragraph paragraph)
                        {
                            var value = ReadParagraph(paragraph).ReplaceLineEndings("\n");
                            if (value.Length > 0) values[column] += values[column].Length == 0 ? value : "\n" + value;
                        }
                        else if (block is W.Table nested)
                        {
                            FlushRow();
                            AddTable(nested);
                        }
                        else if (block is W.SdtBlock or W.AltChunk) WarnUnsupported();
                    }
                }
                FlushRow();
            }
        }

        void AddBlocks(OpenXmlElement parent)
        {
            foreach (var block in parent.ChildElements)
            {
                token.ThrowIfCancellationRequested();
                if (block is W.Paragraph paragraph) AddParagraph(paragraph);
                else if (block is W.Table table) AddTable(table);
                else if (block is W.SdtBlock structured && structured.GetFirstChild<W.SdtContentBlock>() is { } content) AddBlocks(content);
                else if (block is W.CustomXmlBlock) AddBlocks(block);
                else if (block is W.AltChunk) WarnUnsupported();
            }
        }

        AddBlocks(body);
        return new(source, Version, segments, warnings);
    }

    private static string ReadParagraph(W.Paragraph paragraph)
    {
        var text = new StringBuilder();
        foreach (var item in paragraph.Descendants())
        {
            if (item is W.Text value) text.Append(value.Text);
            else if (item is W.TabChar) text.Append('\t');
            else if (item is W.Break or W.CarriageReturn) text.Append('\n');
        }
        return text.ToString();
    }

    private static int? HeadingLevel(W.Paragraph paragraph, IReadOnlyDictionary<string, W.Style> styles)
    {
        static int? FromOutline(W.OutlineLevel? outline) => outline?.Val?.Value is int value && value is >= 0 and <= 8 ? value + 1 : null;
        var explicitOutline = paragraph.ParagraphProperties?.GetFirstChild<W.OutlineLevel>();
        if (explicitOutline is not null) return FromOutline(explicitOutline);
        var id = paragraph.ParagraphProperties?.ParagraphStyleId?.Val?.Value;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (id is not null && visited.Add(id))
        {
            if (styles.TryGetValue(id, out var style))
            {
                var outline = style.StyleParagraphProperties?.GetFirstChild<W.OutlineLevel>();
                if (outline is not null) return FromOutline(outline);
                var parent = style.BasedOn?.Val?.Value;
                if (parent is not null) { id = parent; continue; }
            }
            if (id.Length == 8 && id.StartsWith("Heading", StringComparison.Ordinal) && id[7] is >= '1' and <= '9') return id[7] - '0';
            break;
        }
        return null;
    }
}
