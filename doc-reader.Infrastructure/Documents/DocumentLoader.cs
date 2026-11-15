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

    internal static string ExtractSnapshot(byte[] bytes, string extension, CancellationToken token, long? maxCharactersInPart = null)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        if (extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase)) return ExtractPdfText(stream, token);
        if (extension.Equals(".docx", StringComparison.OrdinalIgnoreCase)) return ExtractWordText(stream, maxCharactersInPart);
        if (extension.Equals(".xlsx", StringComparison.OrdinalIgnoreCase)) return ExtractSpreadsheetText(stream, maxCharactersInPart);
        if (extension.Equals(".pptx", StringComparison.OrdinalIgnoreCase)) return ExtractPresentationText(stream, maxCharactersInPart);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var text = reader.ReadToEnd();
        return extension.Equals(".rtf", StringComparison.OrdinalIgnoreCase) ? ExtractRtfText(text) : text;
    }

    internal static IReadOnlyList<DocumentFragmentSnapshot> ExtractSections(byte[] bytes, string extension, CancellationToken token, long? maxCharactersInPart = null)
    {
        if (!extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase)) return [new(ExtractSnapshot(bytes, extension, token, maxCharactersInPart))];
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

    public static async Task<IReadOnlyList<SourceDocument>> LoadAllAsync(
        string documentRoot,
        CancellationToken cancellationToken)
    {
        var files = Directory.EnumerateFiles(documentRoot, "*", SearchOption.AllDirectories)
            .Where(path => SupportedExtensions.Contains(Path.GetExtension(path)))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var documents = new List<SourceDocument>(files.Length);
        foreach (var path in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var extension = Path.GetExtension(path);
            string text;
            try
            {
                text = extension.ToLowerInvariant() switch
                {
                    ".pdf" => ExtractPdfText(path, cancellationToken),
                    ".docx" => ExtractWordText(path),
                    ".xlsx" => ExtractSpreadsheetText(path),
                    ".pptx" => ExtractPresentationText(path),
                    ".rtf" => ExtractRtfText(await File.ReadAllTextAsync(path, cancellationToken)),
                    _ => await File.ReadAllTextAsync(path, cancellationToken)
                };
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                var relativePath = Path.GetRelativePath(documentRoot, path)
                    .Replace(Path.DirectorySeparatorChar, '/');
                throw new InvalidOperationException($"Could not read document '{relativePath}': {exception.Message}", exception);
            }

            if (!string.IsNullOrWhiteSpace(text))
            {
                var source = Path.GetRelativePath(documentRoot, path)
                    .Replace(Path.DirectorySeparatorChar, '/');
                documents.Add(new SourceDocument(source, text));
            }
        }

        return documents;
    }

    private static string ExtractPdfText(string path, CancellationToken cancellationToken)
    {
        using var stream = File.OpenRead(path);
        return ExtractPdfText(stream, cancellationToken);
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

    private static string ExtractWordText(string path)
    {
        using var stream = File.OpenRead(path);
        return ExtractWordText(stream);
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

    private static string ExtractSpreadsheetText(string path)
    {
        using var stream = File.OpenRead(path);
        return ExtractSpreadsheetText(stream);
    }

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

    private static string ExtractPresentationText(string path)
    {
        using var stream = File.OpenRead(path);
        return ExtractPresentationText(stream);
    }

    private static string ExtractPresentationText(Stream stream, long? maxCharactersInPart = null)
    {
        using var document = PresentationDocument.Open(stream, false, new OpenSettings { MaxCharactersInPart = maxCharactersInPart ?? 0 });
        var slides = document.PresentationPart?.SlideParts ?? Enumerable.Empty<SlidePart>();
        return string.Join(Environment.NewLine + Environment.NewLine,
            slides.Select((slide, index) =>
            {
                if (slide.Slide is null)
                {
                    return string.Empty;
                }

                var text = string.Join(Environment.NewLine,
                    slide.Slide.Descendants<PresentationText>().Select(item => item.Text)
                        .Where(value => !string.IsNullOrWhiteSpace(value)));
                return string.IsNullOrWhiteSpace(text) ? string.Empty : $"Slide {index + 1}:{Environment.NewLine}{text}";
            }).Where(slide => !string.IsNullOrWhiteSpace(slide)));
    }

    private static string ExtractRtfText(string rtf)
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

        var content = RemoveNonTextGroups(rtf);
        var output = new StringBuilder(content.Length);
        for (var index = 0; index < content.Length; index++)
        {
            var current = content[index];
            if (current == '{' || current == '}')
            {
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

        return Regex.Replace(output.ToString(), @"[ \t]+", " ").Trim();
    }

    private static string RemoveNonTextGroups(string rtf)
    {
        var ignoredDestinations = new HashSet<string>(StringComparer.Ordinal)
        {
            "fonttbl", "colortbl", "stylesheet", "info", "pict", "object", "header", "headerl",
            "headerr", "footer", "footerl", "footerr", "generator"
        };
        var output = new StringBuilder(rtf.Length);
        for (var index = 0; index < rtf.Length; index++)
        {
            if (rtf[index] == '{' && TryGetIgnoredGroupEnd(rtf, index, ignoredDestinations, out var endIndex))
            {
                index = endIndex;
                continue;
            }

            output.Append(rtf[index]);
        }

        return output.ToString();
    }

    private static bool TryGetIgnoredGroupEnd(
        string rtf,
        int groupStart,
        HashSet<string> ignoredDestinations,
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
            if (rtf[index] == '\\')
            {
                index++;
                continue;
            }

            if (rtf[index] == '{')
            {
                depth++;
            }
            else if (rtf[index] == '}' && --depth == 0)
            {
                groupEnd = index;
                return true;
            }
        }

        return false;
    }
}
