namespace doc_reader.Application.Models;

public enum SpreadsheetCellPresence { Missing, Present }
public enum SpreadsheetValueKind { Blank, Text, Number, Boolean, Error, Unknown }
public enum SpreadsheetUnitStatus { Unspecified, Unverified, Recognized, Unsupported, Ambiguous }
public enum SpreadsheetDiagnosticSeverity { Warning, Error }
public enum SpreadsheetDiagnosticCode
{
    AmbiguousDelimiter, InvalidEncoding, InvalidStructure, AmbiguousHeader, AmbiguousUnit,
    UnsupportedUnit, UnverifiedUnit, FormulaNotEvaluated, ExternalReference, MacroContent, UnexpectedValueType,
    UnsupportedFeature, LimitExceeded, LegacyEncodingUsed
}

// A cached value is evidence from the file, never a value calculated or verified by the server.
public sealed record SpreadsheetFormula
{
    public string Expression { get; }
    public bool HasCachedValue { get; }
    public SpreadsheetValueKind? CachedKind { get; }
    public string? CachedRawValue { get; }

    public SpreadsheetFormula(string expression, bool hasCachedValue, SpreadsheetValueKind? cachedKind = null, string? cachedRawValue = null)
    {
        if (string.IsNullOrWhiteSpace(expression) || hasCachedValue != cachedKind.HasValue ||
            cachedKind.HasValue && !Enum.IsDefined(cachedKind.Value) || !hasCachedValue && cachedRawValue is not null ||
            hasCachedValue && cachedKind != SpreadsheetValueKind.Blank && cachedRawValue is null ||
            cachedKind == SpreadsheetValueKind.Blank && cachedRawValue is { Length: > 0 })
            throw new ArgumentException("Invalid spreadsheet formula metadata.");
        Expression = expression; HasCachedValue = hasCachedValue; CachedKind = cachedKind; CachedRawValue = cachedRawValue;
    }
}

// Values are raw source strings; numeric parsing and unit conversion require separate explicit rules.
public sealed record SpreadsheetCell
{
    public int Column { get; }
    public SpreadsheetCellPresence Presence { get; }
    public SpreadsheetValueKind Kind { get; }
    public string? RawValue { get; }
    public SpreadsheetFormula? Formula { get; }

    public SpreadsheetCell(int column, SpreadsheetCellPresence presence, SpreadsheetValueKind kind, string? rawValue = null, SpreadsheetFormula? formula = null)
    {
        if (column <= 0 || !Enum.IsDefined(presence) || !Enum.IsDefined(kind) ||
            presence == SpreadsheetCellPresence.Missing && (kind != SpreadsheetValueKind.Blank || rawValue is not null || formula is not null) ||
            presence == SpreadsheetCellPresence.Present && formula is null && kind != SpreadsheetValueKind.Blank && rawValue is null ||
            formula is not null && (presence != SpreadsheetCellPresence.Present || rawValue is not null || kind != SpreadsheetValueKind.Unknown) ||
            kind == SpreadsheetValueKind.Blank && rawValue is { Length: > 0 })
            throw new ArgumentException("Invalid spreadsheet cell.");
        Column = column; Presence = presence; Kind = kind; RawValue = rawValue; Formula = formula;
    }
}

public sealed class SpreadsheetRow
{
    public int Number { get; }
    public IReadOnlyList<SpreadsheetCell> Cells { get; }

    public SpreadsheetRow(int number, IEnumerable<SpreadsheetCell> cells)
    {
        ArgumentNullException.ThrowIfNull(cells);
        var values = cells.ToArray();
        if (number <= 0 || values.Any(value => value is null) ||
            values.Zip(values.Skip(1), (left, right) => left.Column >= right.Column).Any(invalid => invalid))
            throw new ArgumentException("Invalid spreadsheet row or cell order.");
        Number = number; Cells = Array.AsReadOnly(values);
    }
}

// Header and unit rows refer to real cells in this table; unknown data remains null.
public sealed record SpreadsheetColumn
{
    public int Number { get; }
    public int? HeaderRow { get; }
    public string? UnitText { get; }
    public int? UnitSourceRow { get; }
    public SpreadsheetUnitStatus UnitStatus { get; }

    public SpreadsheetColumn(int number, int? headerRow = null, string? unitText = null, int? unitSourceRow = null,
        SpreadsheetUnitStatus unitStatus = SpreadsheetUnitStatus.Unspecified)
    {
        if (number <= 0 || headerRow is <= 0 || unitSourceRow is <= 0 || !Enum.IsDefined(unitStatus) ||
            unitText is not null && string.IsNullOrWhiteSpace(unitText) ||
            (unitStatus == SpreadsheetUnitStatus.Unspecified) != (unitText is null && unitSourceRow is null) ||
            unitStatus != SpreadsheetUnitStatus.Unspecified && (unitText is null || unitSourceRow is null))
            throw new ArgumentException("Invalid spreadsheet column metadata.");
        Number = number; HeaderRow = headerRow; UnitText = unitText; UnitSourceRow = unitSourceRow; UnitStatus = unitStatus;
    }
}

public sealed class ExtractedSpreadsheetTable
{
    public string Id { get; }
    public string? SheetName { get; }
    public char? Delimiter { get; }
    public IReadOnlyList<SpreadsheetRow> Rows { get; }
    public IReadOnlyList<SpreadsheetColumn> Columns { get; }

    public ExtractedSpreadsheetTable(string id, string? sheetName, IEnumerable<SpreadsheetRow> rows, IEnumerable<SpreadsheetColumn>? columns = null, char? delimiter = null)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var rowList = rows.ToArray(); var columnList = columns?.ToArray() ?? [];
        if (string.IsNullOrWhiteSpace(id) || id is "." or ".." || id.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_' or '.')) ||
            sheetName is not null && string.IsNullOrWhiteSpace(sheetName) || delimiter is not (null or ',' or ';' or '\t') ||
            rowList.Any(row => row is null) || columnList.Any(column => column is null) ||
            rowList.Zip(rowList.Skip(1), (left, right) => left.Number >= right.Number).Any(invalid => invalid) ||
            columnList.Zip(columnList.Skip(1), (left, right) => left.Number >= right.Number).Any(invalid => invalid))
            throw new ArgumentException("Invalid spreadsheet table or ordering.");
        var lookup = rowList.ToDictionary(row => row.Number);
        foreach (var column in columnList)
        {
            bool HasSourceCell(int? row) => row is null || lookup.TryGetValue(row.Value, out var value) &&
                value.Cells.Any(cell => cell.Column == column.Number && cell.Presence == SpreadsheetCellPresence.Present);
            if (!HasSourceCell(column.HeaderRow) || !HasSourceCell(column.UnitSourceRow))
                throw new ArgumentException("Spreadsheet column metadata must reference a present source cell.");
        }
        Id = id; SheetName = sheetName; Delimiter = delimiter; Rows = Array.AsReadOnly(rowList); Columns = Array.AsReadOnly(columnList);
    }
}

// Diagnostics contain identifiers and coordinates only, never raw values, formulas or exception details.
public sealed record SpreadsheetDiagnostic(SpreadsheetDiagnosticCode Code, SpreadsheetDiagnosticSeverity Severity,
    string? TableId = null, int? Row = null, int? Column = null);

public sealed class SpreadsheetExtractionResult
{
    public ExtractionSource Source { get; }
    public string ExtractorVersion { get; }
    public IReadOnlyList<ExtractedSpreadsheetTable> Tables { get; }
    public IReadOnlyList<SpreadsheetDiagnostic> Diagnostics { get; }
    public bool HasErrors => Diagnostics.Any(item => item.Severity == SpreadsheetDiagnosticSeverity.Error);

    public SpreadsheetExtractionResult(ExtractionSource source, string extractorVersion, IEnumerable<ExtractedSpreadsheetTable> tables,
        IEnumerable<SpreadsheetDiagnostic>? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(source); ArgumentNullException.ThrowIfNull(tables);
        var tableList = tables.ToArray(); var items = diagnostics?.ToArray() ?? [];
        if (string.IsNullOrWhiteSpace(extractorVersion) || tableList.Any(table => table is null) ||
            tableList.Select(table => table.Id).Distinct(StringComparer.Ordinal).Count() != tableList.Length)
            throw new ArgumentException("Invalid spreadsheet result metadata.");
        var ids = tableList.Select(table => table.Id).ToHashSet(StringComparer.Ordinal);
        if (items.Any(item => item is null || !Enum.IsDefined(item.Code) || !Enum.IsDefined(item.Severity) ||
            item.Row is <= 0 || item.Column is <= 0 || item.TableId is not null && !ids.Contains(item.TableId) ||
            item.TableId is null && (item.Row.HasValue || item.Column.HasValue)))
            throw new ArgumentException("Invalid spreadsheet diagnostics.");
        foreach (var table in tableList)
        {
            bool HasDiagnostic(SpreadsheetDiagnosticCode code, int row, int column) => items.Any(item =>
                item.TableId == table.Id && item.Row == row && item.Column == column && item.Code == code);
            foreach (var row in table.Rows)
                foreach (var cell in row.Cells.Where(cell => cell.Formula is not null))
                    if (!HasDiagnostic(SpreadsheetDiagnosticCode.FormulaNotEvaluated, row.Number, cell.Column))
                        throw new ArgumentException("Formula requires a source-located diagnostic.");
            foreach (var column in table.Columns.Where(column => column.UnitStatus is SpreadsheetUnitStatus.Unverified or SpreadsheetUnitStatus.Unsupported or SpreadsheetUnitStatus.Ambiguous))
            {
                var code = column.UnitStatus switch
                {
                    SpreadsheetUnitStatus.Unverified => SpreadsheetDiagnosticCode.UnverifiedUnit,
                    SpreadsheetUnitStatus.Unsupported => SpreadsheetDiagnosticCode.UnsupportedUnit,
                    _ => SpreadsheetDiagnosticCode.AmbiguousUnit
                };
                if (!HasDiagnostic(code, column.UnitSourceRow!.Value, column.Number))
                    throw new ArgumentException("Unverified unit requires a source-located diagnostic.");
            }
        }
        Source = source; ExtractorVersion = extractorVersion;
        Tables = Array.AsReadOnly(tableList); Diagnostics = Array.AsReadOnly(items);
    }
}
