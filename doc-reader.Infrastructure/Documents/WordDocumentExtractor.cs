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

    internal static DocumentExtractionResult Extract(ExtractionSource source, ReadOnlyMemory<byte> bytes, CancellationToken token, long maxCharactersInPart, int? maxCharacters = null, int? maxSegments = null)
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
        long characters = 0;

        void AddSegment(ExtractionSegment segment)
        {
            if (maxSegments.HasValue && segments.Count >= maxSegments.Value ||
                maxCharacters.HasValue && segment.Text.Length > maxCharacters.Value - characters)
                throw new ExtractionLimitExceededException();
            characters += segment.Text.Length;
            segments.Add(segment);
        }

        string[] Path() => headings.Select(item => item.Text).ToArray();
        void WarnUnsupported()
        {
            if (warnings.All(w => w.Code != ExtractionWarningCode.UnsupportedElement))
                warnings.Add(new(ExtractionWarningCode.UnsupportedElement));
        }

        void AddParagraph(W.Paragraph paragraph)
        {
            token.ThrowIfCancellationRequested();
            var text = ReadParagraph(paragraph, maxCharacters).ReplaceLineEndings("\n");
            if (string.IsNullOrWhiteSpace(text)) return;
            var level = HeadingLevel(paragraph, styles);
            if (level is not null)
            {
                headings.RemoveAll(item => item.Level >= level.Value);
                headings.Add((level.Value, text.Trim()));
                AddSegment(new(segments.Count, text, ExtractionSegmentKind.Heading, sectionPath: Path(), headingLevel: level));
            }
            else AddSegment(new(segments.Count, text, sectionPath: Path()));
        }

        // Walk nested tables with explicit enumerators: document nesting must never
        // consume the managed call stack, even with a large configured XML depth.
        IEnumerable<W.Table> TableSteps(W.Table table)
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
                    if (values.All(string.IsNullOrWhiteSpace)) { Array.Fill(values, ""); return; }
                    if (maxCharacters.HasValue && values.Sum(value => (long)value.Length) + Math.Max(0, values.Length - 1) > maxCharacters.Value - characters)
                        throw new ExtractionLimitExceededException();
                    var text = string.Join('\t', values);
                    if (!string.IsNullOrWhiteSpace(text))
                        AddSegment(new(segments.Count, text, ExtractionSegmentKind.Table, sectionPath: Path(),
                            table: merged ? new(id) : new(id, startRow: rowNumber, endRow: rowNumber, startColumn: 1, endColumn: cells.Length)));
                    Array.Fill(values, "");
                }
                for (var column = 0; column < cells.Length; column++)
                {
                    foreach (var item in cells[column].ChildElements)
                    {
                        token.ThrowIfCancellationRequested();
                        if (item is W.Paragraph paragraph)
                        {
                            var value = ReadParagraph(paragraph, maxCharacters).ReplaceLineEndings("\n");
                            if (value.Length > 0)
                            {
                                var nextLength = (long)values[column].Length + value.Length + (values[column].Length == 0 ? 0 : 1);
                                if (maxCharacters.HasValue && nextLength > maxCharacters.Value - characters)
                                    throw new ExtractionLimitExceededException();
                                values[column] += values[column].Length == 0 ? value : "\n" + value;
                            }
                        }
                        else if (item is W.Table nested) { FlushRow(); yield return nested; }
                        else if (item is W.SdtBlock or W.AltChunk) WarnUnsupported();
                    }
                }
                FlushRow();
            }
        }

        void AddTable(W.Table table)
        {
            var stack = new Stack<IEnumerator<W.Table>>();
            stack.Push(TableSteps(table).GetEnumerator());
            try
            {
                while (stack.Count > 0)
                {
                    token.ThrowIfCancellationRequested();
                    var current = stack.Peek();
                    if (current.MoveNext()) stack.Push(TableSteps(current.Current).GetEnumerator());
                    else { stack.Pop().Dispose(); }
                }
            }
            finally { while (stack.Count > 0) stack.Pop().Dispose(); }
        }

        void AddBlocks(OpenXmlElement root)
        {
            var stack = new Stack<IEnumerator<OpenXmlElement>>();
            stack.Push(root.ChildElements.Cast<OpenXmlElement>().GetEnumerator());
            try
            {
                while (stack.Count > 0)
                {
                    token.ThrowIfCancellationRequested();
                    var current = stack.Peek();
                    if (!current.MoveNext()) { stack.Pop().Dispose(); continue; }
                    var block = current.Current;
                    if (block is W.Paragraph paragraph) AddParagraph(paragraph);
                    else if (block is W.Table table) AddTable(table);
                    else if (block is W.SdtBlock structured && structured.GetFirstChild<W.SdtContentBlock>() is { } content) stack.Push(content.ChildElements.Cast<OpenXmlElement>().GetEnumerator());
                    else if (block is W.CustomXmlBlock) stack.Push(block.ChildElements.Cast<OpenXmlElement>().GetEnumerator());
                    else if (block is W.AltChunk) WarnUnsupported();
                }
            }
            finally { while (stack.Count > 0) stack.Pop().Dispose(); }
        }

        AddBlocks(body);
        return new(source, Version, segments, warnings);
    }

    private static string ReadParagraph(W.Paragraph paragraph, int? maxCharacters)
    {
        var text = new StringBuilder();
        foreach (var item in paragraph.Descendants())
        {
            var value = item switch { W.Text part => part.Text, W.TabChar => "\t", W.Break or W.CarriageReturn => "\n", _ => null };
            if (value is null) continue;
            if (maxCharacters.HasValue && value.Length > maxCharacters.Value - (long)text.Length)
                throw new ExtractionLimitExceededException();
            text.Append(value);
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
