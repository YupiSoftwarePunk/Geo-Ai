using System.Globalization;
using doc_reader.Application.Models;

namespace doc_reader.Application.Services;

// Pure deterministic analysis of an already-authorized source snapshot. This class
// does not load files or authorize access; callers must validate the snapshot/ACL.
public sealed class SamplingTableAnalyzer
{
    public SamplingAnalysisResult Analyze(SpreadsheetExtractionResult snapshot, SamplingAnalysisRequest request)
    {
        ArgumentNullException.ThrowIfNull(snapshot); ArgumentNullException.ThrowIfNull(request);
        if (snapshot.HasErrors || request.DocumentId == Guid.Empty || !string.Equals(snapshot.Source.ContentHash, request.ContentHash, StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(request.TableId) || request.Rows is null || request.MaxRows <= 0 ||
            request.Rows.Count == 0 || request.Rows.Count > request.MaxRows || request.Rows.Any(row => row <= 0) ||
            request.Rows.Distinct().Count() != request.Rows.Count || request.StartColumn <= 0 || request.EndColumn <= 0 ||
            request.ValueColumn <= 0 || request.GroupColumn <= 0 || new[] { request.StartColumn, request.EndColumn, request.ValueColumn, request.GroupColumn }.Distinct().Count() != 4 ||
            request.AnomalyMinimum is null && request.AnomalyMaximum is null ||
            request.AnomalyMinimum > request.AnomalyMaximum || string.IsNullOrWhiteSpace(request.IntervalUnit) ||
            string.IsNullOrWhiteSpace(request.ValueUnit) || request.SequenceColumn.HasValue != request.ExpectedSequenceStep.HasValue ||
            request.SequenceColumn is <= 0 || request.ExpectedSequenceStep is <= 0 ||
            request.ExpectedSequenceStep.HasValue && decimal.Truncate(request.ExpectedSequenceStep.Value) != request.ExpectedSequenceStep.Value ||
            request.SequenceColumn.HasValue && new[] { request.StartColumn, request.EndColumn, request.ValueColumn, request.GroupColumn }.Contains(request.SequenceColumn.Value))
            throw Invalid("Invalid analysis request.");
        var culture = request.NumberFormat switch
        {
            "invariant" => CultureInfo.InvariantCulture,
            "ru-RU" => CultureInfo.GetCultureInfo("ru-RU"),
            _ => throw Invalid("Specify a supported numeric format.")
        };
        var table = snapshot.Tables.SingleOrDefault(item => item.Id == request.TableId) ?? throw Invalid("Table is unavailable.");
        ValidateColumn(table, request.StartColumn, request.IntervalUnit);
        ValidateColumn(table, request.EndColumn, request.IntervalUnit);
        ValidateColumn(table, request.ValueColumn, request.ValueUnit);
        ValidateHeader(table, request.GroupColumn);
        if (request.SequenceColumn is int sequenceColumn) ValidateHeader(table, sequenceColumn);
        var rows = table.Rows.ToDictionary(row => row.Number);
        var observations = new List<(decimal Start, decimal End, decimal? Value, SamplingCellReference StartCell, SamplingCellReference EndCell, SamplingCellReference ValueCell)>();
        var sequences = new List<(decimal Value, SamplingCellReference Cell)>();
        var groupCells = new List<SamplingCellReference>();
        string? groupValue = null;
        foreach (var number in request.Rows.Order())
        {
            if (!rows.TryGetValue(number, out var row)) throw Invalid("Selected source row is unavailable.");
            if (table.Columns.Any(column => column.HeaderRow == number || column.UnitSourceRow == number)) throw Invalid("Header and unit rows are not observations.");
            var group = row.Cells.SingleOrDefault(cell => cell.Column == request.GroupColumn);
            if (group is null || group.Presence != SpreadsheetCellPresence.Present || group.Formula is not null ||
                group.Kind is not (SpreadsheetValueKind.Text or SpreadsheetValueKind.Number) || string.IsNullOrWhiteSpace(group.RawValue))
                throw Invalid("A source group identifier is required for every row.");
            if (groupValue is not null && !string.Equals(groupValue, group.RawValue, StringComparison.Ordinal))
                throw Invalid("Different source groups require separate analyses.");
            groupValue = group.RawValue;
            groupCells.Add(new(request.DocumentId, request.ContentHash, table.Id, table.SheetName, row.Number, request.GroupColumn, group.RawValue));
            var start = Read(row, request.StartColumn, false); var end = Read(row, request.EndColumn, false);
            var value = Read(row, request.ValueColumn, true);
            if (request.SequenceColumn is int sequence)
            {
                var id = Read(row, sequence, false);
                if (decimal.Truncate(id.Value!.Value) != id.Value.Value) throw Invalid("Sequence must be an integer.");
                sequences.Add((id.Value.Value, id.Cell));
            }
            if (start.Value >= end.Value) throw Invalid("Invalid interval boundaries.");
            observations.Add((start.Value!.Value, end.Value!.Value, value.Value, start.Cell, end.Cell, value.Cell));
        }
        // All source rows, units and numbers have been validated before calculations start.
        var sorted = observations.OrderBy(item => item.Start).ThenBy(item => item.End).ToArray();
        var gaps = new List<SamplingGap>();
        for (var i = 1; i < sorted.Length; i++)
        {
            if (sorted[i].Start < sorted[i - 1].End) throw Invalid("Overlapping intervals require clarification.");
            if (sorted[i].Start > sorted[i - 1].End)
            {
                try { gaps.Add(new(sorted[i - 1].End, sorted[i].Start, checked(sorted[i].Start - sorted[i - 1].End), sorted[i - 1].EndCell, sorted[i].StartCell)); }
                catch (OverflowException) { throw Invalid("Gap exceeds supported numeric precision."); }
            }
        }
        var missing = observations.Where(item => item.Value is null).Select(item => new SamplingMissingValue(item.ValueCell)).ToArray();
        var anomalies = observations.Where(item => item.Value.HasValue &&
            (request.AnomalyMinimum.HasValue && item.Value.Value < request.AnomalyMinimum.Value ||
             request.AnomalyMaximum.HasValue && item.Value.Value > request.AnomalyMaximum.Value))
            .Select(item => new SamplingAnomaly(item.Value!.Value, item.ValueCell,
                request.AnomalyMinimum.HasValue && item.Value.Value < request.AnomalyMinimum.Value ? "below_minimum" : "above_maximum")).ToArray();
        var present = observations.Where(item => item.Value.HasValue).ToArray();
        var sequenceBreaks = new List<SamplingSequenceBreak>();
        for (var i = 1; i < sequences.Count; i++)
        {
            decimal difference;
            try { difference = checked(sequences[i].Value - sequences[i - 1].Value); }
            catch (OverflowException) { throw Invalid("Sequence difference exceeds supported numeric precision."); }
            if (difference != request.ExpectedSequenceStep)
                sequenceBreaks.Add(new(sequences[i - 1].Value, sequences[i].Value, request.ExpectedSequenceStep!.Value, sequences[i - 1].Cell, sequences[i].Cell));
        }
        SamplingComparison? comparison = null;
        if (present.Length >= 2)
        {
            try
            {
                comparison = new(present[0].Value!.Value, present[^1].Value!.Value,
                checked(present[^1].Value!.Value - present[0].Value!.Value), present[0].ValueCell, present[^1].ValueCell);
            }
            catch (OverflowException) { throw Invalid("Comparison exceeds supported numeric precision."); }
        }
        return new("interval gaps: next.start - previous.end in interval order; sequence: next - previous in source-row order; comparison: last - first in source-row order; anomaly: explicit inclusive bounds",
            ["No unit conversion or formula evaluation; results apply only to selected rows.", "Unit strings must be confirmed by a domain specialist; matching labels do not establish physical compatibility.", "Missing values are reported, never estimated.",
             "CSV text numbers use the explicitly selected numeric format; spreadsheet numeric cells use invariant format."],
            request with { Rows = Array.AsReadOnly(request.Rows.ToArray()) }, snapshot.ExtractorVersion, snapshot.Source.Id,
            groupValue!, groupCells,
            request.IntervalUnit, request.ValueUnit, request.NumberFormat, request.MaxRows, request.AnomalyMinimum, request.AnomalyMaximum, gaps, missing, anomalies, sequenceBreaks, comparison);

        (decimal? Value, SamplingCellReference Cell) Read(SpreadsheetRow row, int column, bool optional)
        {
            var cell = row.Cells.SingleOrDefault(item => item.Column == column);
            var reference = new SamplingCellReference(request.DocumentId, request.ContentHash, table.Id, table.SheetName,
                row.Number, column, cell?.RawValue);
            if (cell is null || cell.Presence == SpreadsheetCellPresence.Missing || cell.Kind == SpreadsheetValueKind.Blank)
            {
                if (optional) return (null, reference);
                throw Invalid("Interval value is missing.");
            }
            if (cell.Formula is not null || cell.Kind is not (SpreadsheetValueKind.Number or SpreadsheetValueKind.Text) || string.IsNullOrWhiteSpace(cell.RawValue))
                throw Invalid("Unsupported cell type or formula.");
            var format = cell.Kind == SpreadsheetValueKind.Number ? CultureInfo.InvariantCulture : culture;
            const NumberStyles style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;
            if (!decimal.TryParse(cell.RawValue.Trim(), style, format, out var number)) throw Invalid("Invalid numeric value.");
            return (number, reference);
        }
    }

    private static void ValidateColumn(ExtractedSpreadsheetTable table, int number, string requestedUnit)
    {
        var (column, header) = ValidateHeader(table, number);
        // CSV headers have no unit metadata; accept only an explicit caller-selected
        // unit literally present as a terminal parenthesized/bracketed header label.
        if (column.UnitStatus == SpreadsheetUnitStatus.Unspecified)
        {
            if (header.RawValue!.EndsWith($" ({requestedUnit})", StringComparison.Ordinal) ||
                header.RawValue.EndsWith($" [{requestedUnit}]", StringComparison.Ordinal)) return;
            throw Invalid("Unit requires clarification.");
        }
        if (column.UnitStatus is not (SpreadsheetUnitStatus.Recognized or SpreadsheetUnitStatus.Unverified) ||
            !string.Equals(column.UnitText, requestedUnit, StringComparison.Ordinal)) throw Invalid("Unit requires clarification.");
        var unitCell = table.Rows.Single(row => row.Number == column.UnitSourceRow).Cells.Single(cell => cell.Column == number);
        if (unitCell.Kind != SpreadsheetValueKind.Text || unitCell.Formula is not null ||
            unitCell.RawValue is null || !unitCell.RawValue.Contains(requestedUnit, StringComparison.Ordinal))
            throw Invalid("Unit source requires clarification.");
    }

    private static (SpreadsheetColumn Column, SpreadsheetCell Header) ValidateHeader(ExtractedSpreadsheetTable table, int number)
    {
        var column = table.Columns.SingleOrDefault(item => item.Number == number) ?? throw Invalid("Column is unavailable.");
        if (column.HeaderRow is not int headerRow) throw Invalid("Column header requires clarification.");
        var header = table.Rows.Single(row => row.Number == headerRow).Cells.Single(cell => cell.Column == number);
        if (header.Kind != SpreadsheetValueKind.Text || string.IsNullOrWhiteSpace(header.RawValue) || header.Formula is not null)
            throw Invalid("Column header requires clarification.");
        var duplicates = table.Columns.Where(item => item.HeaderRow.HasValue).Count(item =>
            string.Equals(table.Rows.Single(row => row.Number == item.HeaderRow).Cells.Single(cell => cell.Column == item.Number).RawValue,
                header.RawValue, StringComparison.OrdinalIgnoreCase));
        if (duplicates != 1) throw Invalid("Duplicate column headers require clarification.");
        return (column, header);
    }

    private static ArgumentException Invalid(string message) => new(message);
}
