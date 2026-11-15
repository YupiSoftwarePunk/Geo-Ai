using System.Globalization;
using System.IO.Compression;
using System.Xml;
using DocumentFormat.OpenXml.Packaging;
using doc_reader.Application.Contracts;
using doc_reader.Application.Models;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace doc_reader.Infrastructure.Documents;

public sealed record XlsxExtractionOptions
{
    public required int MaxBytes { get; init; }
    public required long MaxUncompressedBytes { get; init; }
    public required int MaxArchiveEntries { get; init; }
    public required int MaxSheets { get; init; }
    public required int MaxRows { get; init; }
    public required int MaxColumns { get; init; }
    public required int MaxCells { get; init; }
    public int? HeaderRow { get; init; }
    public int? UnitRow { get; init; }
}

// Isolated structured extraction. Limits are supplied by the caller, not an inferred policy.
public sealed class XlsxSpreadsheetExtractor : ISpreadsheetExtractor
{
    private readonly XlsxExtractionOptions options;

    public XlsxSpreadsheetExtractor(XlsxExtractionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.MaxBytes <= 0 || options.MaxUncompressedBytes <= 0 || options.MaxArchiveEntries <= 0 ||
            options.MaxSheets <= 0 || options.MaxRows <= 0 || options.MaxColumns <= 0 || options.MaxCells <= 0 ||
            options.HeaderRow is <= 0 or > 1048576 || options.UnitRow is <= 0 or > 1048576) throw new ArgumentException("Invalid XLSX extraction options.", nameof(options));
        this.options = options;
    }

    public string Version => $"xlsx-v2:{options.HeaderRow?.ToString(CultureInfo.InvariantCulture) ?? "no-header"}:{options.UnitRow?.ToString(CultureInfo.InvariantCulture) ?? "no-units"}";
    public bool Supports(string extension) => string.Equals(extension, ".xlsx", StringComparison.OrdinalIgnoreCase);

    public Task<SpreadsheetExtractionResult> ExtractAsync(ExtractionSource source, ReadOnlyMemory<byte> content, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        token.ThrowIfCancellationRequested();
        if (!Supports(Path.GetExtension(source.FileName))) return Task.FromResult(Failure(source, SpreadsheetDiagnosticCode.UnsupportedFeature));
        if (content.Length > options.MaxBytes) return Task.FromResult(Failure(source, SpreadsheetDiagnosticCode.LimitExceeded));
        try
        {
            using var stream = new MemoryStream(content.ToArray(), false);
            var hasExternalReference = false;
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Read, true))
            {
                if (archive.Entries.Count > options.MaxArchiveEntries) return Task.FromResult(Failure(source, SpreadsheetDiagnosticCode.LimitExceeded));
                long total = 0;
                foreach (var entry in archive.Entries)
                {
                    token.ThrowIfCancellationRequested();
                    if (entry.Length > options.MaxUncompressedBytes - total) return Task.FromResult(Failure(source, SpreadsheetDiagnosticCode.LimitExceeded));
                    total += entry.Length;
                    if (entry.FullName.EndsWith("/vbaProject.bin", StringComparison.OrdinalIgnoreCase))
                        return Task.FromResult(Failure(source, SpreadsheetDiagnosticCode.MacroContent));
                    if (entry.FullName.EndsWith(".rels", StringComparison.OrdinalIgnoreCase) ||
                        entry.FullName.Equals("[Content_Types].xml", StringComparison.OrdinalIgnoreCase))
                    {
                        using var xml = XmlReader.Create(entry.Open(), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                        while (xml.Read())
                        {
                            token.ThrowIfCancellationRequested();
                            if (xml.NodeType != XmlNodeType.Element) continue;
                            var contentType = xml.GetAttribute("ContentType");
                            if (contentType is not null && (contentType.Contains("macroEnabled", StringComparison.OrdinalIgnoreCase) ||
                                contentType.Contains("vbaProject", StringComparison.OrdinalIgnoreCase)))
                                return Task.FromResult(Failure(source, SpreadsheetDiagnosticCode.MacroContent));
                            var relationshipType = xml.GetAttribute("Type");
                            if (relationshipType is not null && relationshipType.Contains("vbaProject", StringComparison.OrdinalIgnoreCase))
                                return Task.FromResult(Failure(source, SpreadsheetDiagnosticCode.MacroContent));
                            if (string.Equals(xml.GetAttribute("TargetMode"), "External", StringComparison.OrdinalIgnoreCase)) hasExternalReference = true;
                        }
                    }
                }
            }
            stream.Position = 0;
            using var document = SpreadsheetDocument.Open(stream, false, new OpenSettings { MaxCharactersInPart = options.MaxUncompressedBytes });
            if (document.DocumentType != DocumentFormat.OpenXml.SpreadsheetDocumentType.Workbook)
                return Task.FromResult(Failure(source, SpreadsheetDiagnosticCode.UnsupportedFeature));
            return Task.FromResult(Read(source, document, hasExternalReference, token));
        }
        catch (Exception error) when (error is InvalidDataException or IOException or OpenXmlPackageException or XmlException or FormatException or OverflowException or ArgumentException)
        {
            return Task.FromResult(Failure(source, SpreadsheetDiagnosticCode.InvalidStructure));
        }
    }

    private SpreadsheetExtractionResult Read(ExtractionSource source, SpreadsheetDocument document, bool hasExternalReference, CancellationToken token)
    {
        var workbook = document.WorkbookPart;
        var sheets = workbook?.Workbook?.Sheets?.Elements<S.Sheet>().ToArray();
        if (workbook is null || sheets is null || sheets.Length == 0) return Failure(source, SpreadsheetDiagnosticCode.InvalidStructure);
        if (sheets.Length > options.MaxSheets) return Failure(source, SpreadsheetDiagnosticCode.LimitExceeded);
        var strings = workbook.SharedStringTablePart?.SharedStringTable?.Elements<S.SharedStringItem>().Select(item => item.InnerText).ToArray() ?? [];
        var tables = new List<ExtractedSpreadsheetTable>();
        var diagnostics = new List<SpreadsheetDiagnostic>();
        if (hasExternalReference) diagnostics.Add(new(SpreadsheetDiagnosticCode.ExternalReference, SpreadsheetDiagnosticSeverity.Warning));
        var totalRows = 0; var totalCells = 0;
        foreach (var sheet in sheets)
        {
            token.ThrowIfCancellationRequested();
            if (sheet.Id?.Value is not string id || string.IsNullOrWhiteSpace(sheet.Name?.Value) || workbook.GetPartById(id) is not WorksheetPart part || part.Worksheet is null)
                return Failure(source, SpreadsheetDiagnosticCode.InvalidStructure);
            var tableId = $"sheet-{tables.Count + 1}";
            var rows = new List<SpreadsheetRow>();
            var previousRow = 0;
            foreach (var row in part.Worksheet.GetFirstChild<S.SheetData>()?.Elements<S.Row>() ?? [])
            {
                token.ThrowIfCancellationRequested();
                if (++totalRows > options.MaxRows) return Failure(source, SpreadsheetDiagnosticCode.LimitExceeded);
                if (row.RowIndex?.Value is not uint rowIndex || rowIndex is 0 or > 1048576 || rowIndex <= previousRow)
                    return Failure(source, SpreadsheetDiagnosticCode.InvalidStructure);
                previousRow = (int)rowIndex;
                var cells = new List<SpreadsheetCell>();
                var previousColumn = 0;
                foreach (var cell in row.Elements<S.Cell>())
                {
                    token.ThrowIfCancellationRequested();
                    if (++totalCells > options.MaxCells) return Failure(source, SpreadsheetDiagnosticCode.LimitExceeded);
                    if (!TryAddress(cell.CellReference?.Value, out var column, out var addressRow) || addressRow != previousRow || column <= previousColumn)
                        return Failure(source, SpreadsheetDiagnosticCode.InvalidStructure);
                    if (column > options.MaxColumns) return Failure(source, SpreadsheetDiagnosticCode.LimitExceeded);
                    previousColumn = column;
                    if (!TryCell(cell, column, strings, out var value, out var unsupportedFormula)) return Failure(source, SpreadsheetDiagnosticCode.InvalidStructure);
                    cells.Add(value!);
                    if (value!.Formula is not null)
                        diagnostics.Add(new(SpreadsheetDiagnosticCode.FormulaNotEvaluated, SpreadsheetDiagnosticSeverity.Warning, tableId, previousRow, column));
                    if (unsupportedFormula)
                    {
                        diagnostics.Add(new(SpreadsheetDiagnosticCode.FormulaNotEvaluated, SpreadsheetDiagnosticSeverity.Warning, tableId, previousRow, column));
                        diagnostics.Add(new(SpreadsheetDiagnosticCode.UnsupportedFeature, SpreadsheetDiagnosticSeverity.Warning, tableId, previousRow, column));
                    }
                    if (value.Kind == SpreadsheetValueKind.Error || value.Formula?.CachedKind == SpreadsheetValueKind.Error ||
                        value.Kind == SpreadsheetValueKind.Boolean && value.RawValue is not ("0" or "1"))
                        diagnostics.Add(new(SpreadsheetDiagnosticCode.UnexpectedValueType, SpreadsheetDiagnosticSeverity.Warning, tableId, previousRow, column));
                }
                rows.Add(new SpreadsheetRow(previousRow, cells));
            }
            var columns = new SortedDictionary<int, SpreadsheetColumn>();
            if (options.HeaderRow is int headerNumber)
            {
                var header = rows.FirstOrDefault(row => row.Number == headerNumber);
                if (header is null) return Failure(source, SpreadsheetDiagnosticCode.InvalidStructure);
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var cell in header.Cells)
                {
                    columns.Add(cell.Column, new(cell.Column, headerNumber));
                    var name = cell.RawValue?.Trim();
                    if (cell.Kind != SpreadsheetValueKind.Text || string.IsNullOrEmpty(name) || !names.Add(name))
                        diagnostics.Add(new(SpreadsheetDiagnosticCode.AmbiguousHeader, SpreadsheetDiagnosticSeverity.Warning, tableId, headerNumber, cell.Column));
                }
            }
            if (options.UnitRow is int unitNumber)
            {
                var unitRow = rows.FirstOrDefault(row => row.Number == unitNumber);
                if (unitRow is null) return Failure(source, SpreadsheetDiagnosticCode.InvalidStructure);
                foreach (var cell in unitRow.Cells)
                {
                    if (cell.Kind == SpreadsheetValueKind.Blank) continue;
                    if (cell.Kind != SpreadsheetValueKind.Text || string.IsNullOrWhiteSpace(cell.RawValue))
                    {
                        diagnostics.Add(new(SpreadsheetDiagnosticCode.AmbiguousUnit, SpreadsheetDiagnosticSeverity.Warning, tableId, unitNumber, cell.Column));
                        continue;
                    }
                    columns.TryGetValue(cell.Column, out var previous);
                    columns[cell.Column] = new(cell.Column, previous?.HeaderRow, cell.RawValue, unitNumber, SpreadsheetUnitStatus.Unverified);
                    diagnostics.Add(new(SpreadsheetDiagnosticCode.UnverifiedUnit, SpreadsheetDiagnosticSeverity.Warning, tableId, unitNumber, cell.Column));
                }
            }
            tables.Add(new ExtractedSpreadsheetTable(tableId, sheet.Name!.Value, rows, columns.Values));
        }
        return new SpreadsheetExtractionResult(source, Version, tables, diagnostics);
    }

    private static bool TryCell(S.Cell cell, int column, string[] strings, out SpreadsheetCell? result, out bool unsupportedFormula)
    {
        result = null;
        unsupportedFormula = false;
        var raw = cell.CellValue?.Text;
        var type = cell.DataType?.Value;
        var kind = SpreadsheetValueKind.Blank;
        if (type == S.CellValues.SharedString)
        {
            if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var index) || index < 0 || index >= strings.Length) return false;
            raw = strings[index]; kind = SpreadsheetValueKind.Text;
        }
        else if (type == S.CellValues.InlineString)
        {
            if (cell.InlineString is null) return false;
            raw = cell.InlineString.InnerText; kind = SpreadsheetValueKind.Text;
        }
        else if (raw is not null)
        {
            if (type is null || type == S.CellValues.Number) kind = SpreadsheetValueKind.Number;
            else if (type == S.CellValues.Boolean) kind = SpreadsheetValueKind.Boolean;
            else if (type == S.CellValues.Error) kind = SpreadsheetValueKind.Error;
            else if (type == S.CellValues.String || type == S.CellValues.Date) kind = SpreadsheetValueKind.Text;
            else return false;
        }
        if (cell.CellFormula is { } formula)
        {
            if (string.IsNullOrWhiteSpace(formula.Text))
            {
                // Shared/unsupported formulas may contain no expression here. Do not treat their cache as a value.
                unsupportedFormula = true;
                result = new SpreadsheetCell(column, SpreadsheetCellPresence.Present, SpreadsheetValueKind.Unknown, "");
                return true;
            }
            result = new SpreadsheetCell(column, SpreadsheetCellPresence.Present, SpreadsheetValueKind.Unknown,
                formula: new SpreadsheetFormula(formula.Text, raw is not null, raw is null ? null : kind, raw));
        }
        else result = new SpreadsheetCell(column, SpreadsheetCellPresence.Present, kind, raw);
        return true;
    }

    private static bool TryAddress(string? address, out int column, out int row)
    {
        column = 0; row = 0;
        if (string.IsNullOrEmpty(address)) return false;
        var index = 0;
        while (index < address.Length && address[index] is >= 'A' and <= 'Z')
        {
            column = column * 26 + address[index++] - 'A' + 1;
            if (column > 16384) return false;
        }
        var digits = address.AsSpan(index);
        return column > 0 && !digits.IsEmpty && digits[0] != '0' && !digits.ContainsAnyExceptInRange('0', '9') &&
            int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out row) && row <= 1048576;
    }

    private SpreadsheetExtractionResult Failure(ExtractionSource source, SpreadsheetDiagnosticCode code) =>
        new(source, Version, [], [new(code, SpreadsheetDiagnosticSeverity.Error)]);
}
