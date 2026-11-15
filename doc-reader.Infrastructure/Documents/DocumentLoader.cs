using System.Text;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using UglyToad.PdfPig;
using PdfTextExtractor = UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor.ContentOrderTextExtractor;
using PresentationText = DocumentFormat.OpenXml.Drawing.Text;
using SpreadsheetCellValues = DocumentFormat.OpenXml.Spreadsheet.CellValues;
using WordText = DocumentFormat.OpenXml.Wordprocessing.Text;

using doc_reader.Application.Models;

namespace doc_reader.Infrastructure.Documents;

internal static class DocumentLoader
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".rtf", ".csv", ".tsv", ".json", ".xml", ".html", ".htm",
        ".log", ".yaml", ".yml", ".ini", ".toml", ".cs", ".js", ".ts", ".py",
        ".java", ".sql", ".sh", ".ps1", ".pdf", ".docx", ".xlsx", ".pptx"
    };

    public static IReadOnlyList<string> GetSupportedExtensions() =>
        SupportedExtensions.OrderBy(extension => extension, StringComparer.OrdinalIgnoreCase).ToArray();

    internal static string ExtractSnapshot(byte[] bytes, string extension, CancellationToken token,
        long? maxCharactersInPart = null, int? maxCharacters = null, int? maxRtfDepth = null)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        if (extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase)) return ExtractPdfText(stream, token);
        if (extension.Equals(".docx", StringComparison.OrdinalIgnoreCase)) return ExtractWordText(stream, maxCharactersInPart);
        if (extension.Equals(".xlsx", StringComparison.OrdinalIgnoreCase)) return ExtractSpreadsheetText(stream, maxCharactersInPart);
        if (extension.Equals(".pptx", StringComparison.OrdinalIgnoreCase)) return ExtractPresentationText(stream, maxCharactersInPart, maxCharacters, token);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var text = reader.ReadToEnd();
        return extension.Equals(".rtf", StringComparison.OrdinalIgnoreCase) ? ExtractRtfText(text, token, maxCharacters, maxRtfDepth) : text;
    }

    internal static IReadOnlyList<DocumentFragmentSnapshot> ExtractSections(byte[] bytes, string extension, CancellationToken token,
        long? maxCharactersInPart = null, int? maxCharacters = null, int? maxRtfDepth = null)
    {
        if (!extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            return [new(ExtractSnapshot(bytes, extension, token, maxCharactersInPart, maxCharacters, maxRtfDepth))];
        using var stream = new MemoryStream(bytes, writable: false);
        using var pdf = PdfDocument.Open(stream);
        var pages = new List<DocumentFragmentSnapshot>();
        foreach (var page in pdf.GetPages())
        {
            token.ThrowIfCancellationRequested();
            pages.Add(new(PdfTextExtractor.GetText(page), page.Number));
        }
        return pages;
    }

    private static string ExtractPdfText(Stream stream, CancellationToken cancellationToken)
    {
        using var pdf = PdfDocument.Open(stream);
        var pages = new List<string>(pdf.NumberOfPages);
        foreach (var page in pdf.GetPages())
        {
            cancellationToken.ThrowIfCancellationRequested();
            pages.Add(PdfTextExtractor.GetText(page));
        }

        return string.Join(Environment.NewLine, pages);
    }

    private static string ExtractWordText(Stream stream, long? maxCharactersInPart = null)
    {
        using var document = WordprocessingDocument.Open(stream, false, new OpenSettings { MaxCharactersInPart = maxCharactersInPart ?? 0 });
        var body = document.MainDocumentPart?.Document?.Body;
        return body is null ? string.Empty : ReadWordBlocks(body);
    }

    private static string ReadWordBlocks(DocumentFormat.OpenXml.OpenXmlElement parent) =>
        string.Join(Environment.NewLine, parent.ChildElements.Select(element => element switch
        {
            DocumentFormat.OpenXml.Wordprocessing.Paragraph paragraph => string.Concat(paragraph.Descendants().Select(item => item switch
            {
                WordText text => text.Text,
                DocumentFormat.OpenXml.Wordprocessing.TabChar => "\t",
                DocumentFormat.OpenXml.Wordprocessing.Break => Environment.NewLine,
                _ => string.Empty
            })),
            DocumentFormat.OpenXml.Wordprocessing.Table table => string.Join(Environment.NewLine,
                table.Elements<DocumentFormat.OpenXml.Wordprocessing.TableRow>().Select(row => string.Join("\t",
                    row.Elements<DocumentFormat.OpenXml.Wordprocessing.TableCell>().Select(ReadWordBlocks)))),
            _ => ReadWordBlocks(element)
        }).Where(text => !string.IsNullOrWhiteSpace(text)));

    private static string ExtractSpreadsheetText(Stream stream, long? maxCharactersInPart = null)
    {
        using var document = SpreadsheetDocument.Open(stream, false, new OpenSettings { MaxCharactersInPart = maxCharactersInPart ?? 0 });
        var workbook = document.WorkbookPart;
        var sheets = workbook?.Workbook?.Sheets;
        if (workbook is null || sheets is null)
        {
            return string.Empty;
        }

        var sharedStrings = workbook.SharedStringTablePart?.SharedStringTable?
            .Elements<SharedStringItem>()
            .Select(item => item.InnerText)
            .ToArray() ?? Array.Empty<string>();
        var rows = new List<string>();
        foreach (var sheet in sheets.Elements<Sheet>())
        {
            if (sheet.Id?.Value is not string relationshipId ||
                workbook.GetPartById(relationshipId) is not WorksheetPart worksheetPart)
            {
                continue;
            }

            rows.Add($"Sheet: {sheet.Name?.Value}");
            var worksheet = worksheetPart.Worksheet;
            if (worksheet is null)
            {
                continue;
            }

            foreach (var row in worksheet.Descendants<Row>())
            {
                var cells = new List<string>();
                foreach (var cell in row.Elements<Cell>())
                {
                    var column = cell.CellReference?.Value is { } reference ? SpreadsheetColumn(reference) : cells.Count;
                    if (column < cells.Count) throw new InvalidDataException("Spreadsheet cells must have ordered, distinct column addresses.");
                    while (cells.Count < column) cells.Add(string.Empty);
                    cells.Add(GetCellText(cell, sharedStrings));
                }
                var line = string.Join("\t", cells);
                if (!string.IsNullOrWhiteSpace(line))
                {
                    rows.Add(line);
                }
            }
        }

        return string.Join(Environment.NewLine, rows);
    }

    private static int SpreadsheetColumn(string reference)
    {
        // XLSX has at most 16,384 columns (XFD) and 1,048,576 rows.
        var column = 0;
        var position = 0;
        while (position < reference.Length && reference[position] is >= 'A' and <= 'Z')
        {
            column = column * 26 + reference[position++] - 'A' + 1;
            if (column > 16384) throw new InvalidDataException("Spreadsheet column is outside XLSX bounds.");
        }
        var digits = reference.AsSpan(position);
        if (column == 0 || digits.IsEmpty || digits[0] == '0' ||
            digits.ContainsAnyExceptInRange('0', '9') || !int.TryParse(digits, out var row) || row > 1048576)
            throw new InvalidDataException("Invalid spreadsheet cell address.");
        return column - 1;
    }

    private static string GetCellText(Cell cell, IReadOnlyList<string> sharedStrings)
    {
        if (cell.DataType?.Value == SpreadsheetCellValues.SharedString &&
            int.TryParse(cell.CellValue?.Text, out var sharedStringIndex) &&
            sharedStringIndex >= 0 && sharedStringIndex < sharedStrings.Count)
        {
            return sharedStrings[sharedStringIndex];
        }

        return cell.InlineString?.InnerText ?? cell.CellValue?.Text ?? string.Empty;
    }

    private static string ExtractPresentationText(Stream stream, long? maxCharactersInPart, int? maxCharacters, CancellationToken token)
    {
        using var document = PresentationDocument.Open(stream, false, new OpenSettings { MaxCharactersInPart = maxCharactersInPart ?? 0 });
        var slides = document.PresentationPart?.SlideParts ?? Enumerable.Empty<SlidePart>();
        var output = new StringBuilder();
        void Append(string value)
        {
            if (maxCharacters.HasValue && value.Length > maxCharacters.Value - (long)output.Length)
                throw new ExtractionLimitExceededException();
            output.Append(value);
        }
        var index = 0;
        var hasPreviousSlide = false;
        foreach (var slide in slides)
        {
            token.ThrowIfCancellationRequested();
            index++;
            if (slide.Slide is null) continue;
            var firstText = true;
            foreach (var item in slide.Slide.Descendants<PresentationText>())
            {
                token.ThrowIfCancellationRequested();
                var value = item.Text;
                if (string.IsNullOrWhiteSpace(value)) continue;
                if (firstText)
                {
                    if (hasPreviousSlide) Append(Environment.NewLine + Environment.NewLine);
                    Append($"Slide {index}:{Environment.NewLine}");
                    firstText = false;
                    hasPreviousSlide = true;
                }
                else Append(Environment.NewLine);
                Append(value);
            }
        }
        return output.ToString();
    }

    private static string ExtractRtfText(string rtf, CancellationToken token, int? maxCharacters, int? maxDepth)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var codePageMatch = Regex.Match(rtf, @"\\ansicpg(\d+)");
        var codePage = codePageMatch.Success && int.TryParse(codePageMatch.Groups[1].Value, out var parsedCodePage)
            ? parsedCodePage
            : 1252;

        Encoding ansiEncoding;
        try
        {
            ansiEncoding = Encoding.GetEncoding(codePage);
        }
        catch (ArgumentException)
        {
            ansiEncoding = Encoding.GetEncoding(1252);
        }

        var output = new StringBuilder();
        var depth = 0;
        var content = rtf;
        for (var index = 0; index < content.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            if (maxCharacters.HasValue && output.Length > maxCharacters.Value) throw new ExtractionLimitExceededException();
            var current = content[index];
            if (current == '{')
            {
                if (maxDepth.HasValue && depth >= maxDepth.Value) throw new ExtractionLimitExceededException();
                if (TryGetIgnoredGroupEnd(content, index, IgnoredRtfDestinations, depth, maxDepth, token, out var end))
                    index = end;
                else depth++;
                continue;
            }
            if (current == '}')
            {
                if (depth-- == 0) throw new InvalidDataException("Invalid RTF group.");
                continue;
            }

            if (current != '\\' || index + 1 >= content.Length)
            {
                output.Append(current);
                continue;
            }

            var next = content[++index];
            if (next == '\'')
            {
                if (index + 2 < content.Length &&
                    byte.TryParse(content.AsSpan(index + 1, 2), System.Globalization.NumberStyles.HexNumber, null, out var value))
                {
                    output.Append(ansiEncoding.GetString(new[] { value }));
                    index += 2;
                }

                continue;
            }

            if (char.IsLetter(next))
            {
                var wordStart = index;
                while (index + 1 < content.Length && char.IsLetter(content[index + 1]))
                {
                    index++;
                }

                var word = content[wordStart..(index + 1)];
                var numberStart = index + 1;
                if (numberStart < content.Length && content[numberStart] == '-')
                {
                    numberStart++;
                }

                while (numberStart < content.Length && char.IsDigit(content[numberStart]))
                {
                    numberStart++;
                }

                if (numberStart > index + 1)
                {
                    var numberText = content[(index + 1)..numberStart];
                    if (word == "u" && short.TryParse(numberText, out var unicodeValue))
                    {
                        output.Append((char)unicodeValue);
                    }

                    index = numberStart - 1;
                }

                if (index + 1 < content.Length && content[index + 1] == ' ')
                {
                    index++;
                }

                if (word is "par" or "line")
                {
                    output.AppendLine();
                }
                else if (word == "tab")
                {
                    output.Append(' ');
                }

                continue;
            }

            switch (next)
            {
                case '\\':
                case '{':
                case '}':
                    output.Append(next);
                    break;
                case '~':
                case '_':
                    output.Append(' ');
                    break;
                    // Other RTF control symbols affect formatting only and are ignored.
            }
        }

        if (depth != 0) throw new InvalidDataException("RTF group was not terminated.");
        if (maxCharacters.HasValue && output.Length > maxCharacters.Value) throw new ExtractionLimitExceededException();
        return Regex.Replace(output.ToString(), @"[ \t]+", " ").Trim();
    }

    private static readonly HashSet<string> IgnoredRtfDestinations = new(StringComparer.Ordinal)
    {
        "fonttbl", "colortbl", "stylesheet", "info", "pict", "object", "header", "headerl",
        "headerr", "footer", "footerl", "footerr", "generator"
    };

    private static bool TryGetIgnoredGroupEnd(
        string rtf,
        int groupStart,
        HashSet<string> ignoredDestinations,
        int parentDepth,
        int? maxDepth,
        CancellationToken token,
        out int groupEnd)
    {
        groupEnd = groupStart;
        var index = groupStart + 1;
        if (index < rtf.Length && rtf[index] == '\\' && index + 1 < rtf.Length && rtf[index + 1] == '*')
        {
            index += 2;
        }

        if (index >= rtf.Length || rtf[index] != '\\')
        {
            return false;
        }

        index++;
        var wordStart = index;
        while (index < rtf.Length && char.IsLetter(rtf[index]))
        {
            index++;
        }

        if (!ignoredDestinations.Contains(rtf[wordStart..index]))
        {
            return false;
        }

        var depth = 0;
        for (index = groupStart; index < rtf.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            if (rtf[index] == '\\')
            {
                index++;
                continue;
            }

            if (rtf[index] == '{')
            {
                depth++;
                if (maxDepth.HasValue && (long)parentDepth + depth > maxDepth.Value)
                    throw new ExtractionLimitExceededException();
            }
            else if (rtf[index] == '}' && --depth == 0)
            {
                groupEnd = index;
                return true;
            }
        }

        throw new InvalidDataException("RTF destination was not terminated.");
    }
}
