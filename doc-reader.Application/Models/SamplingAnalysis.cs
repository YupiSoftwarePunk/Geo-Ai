namespace doc_reader.Application.Models;

// Column and row numbers are the one-based coordinates of the source file.
public sealed record SamplingAnalysisRequest(Guid DocumentId, string ContentHash, string TableId,
    int StartColumn, int EndColumn, int ValueColumn, int GroupColumn, IReadOnlyList<int> Rows,
    string IntervalUnit, string ValueUnit, string NumberFormat, int MaxRows,
    decimal? AnomalyMinimum, decimal? AnomalyMaximum)
{
    public int? SequenceColumn { get; init; }
    public decimal? ExpectedSequenceStep { get; init; }
}

public sealed record SamplingCellReference(Guid DocumentId, string ContentHash, string TableId,
    string? Sheet, int Row, int Column, string? RawValue);

public sealed record SamplingGap(decimal From, decimal To, decimal Length, SamplingCellReference PreviousEnd, SamplingCellReference NextStart);
public sealed record SamplingAnomaly(decimal Value, SamplingCellReference Cell, string Criterion);
public sealed record SamplingMissingValue(SamplingCellReference Cell);
public sealed record SamplingSequenceBreak(decimal Previous, decimal Next, decimal ExpectedStep,
    SamplingCellReference PreviousCell, SamplingCellReference NextCell);
public sealed record SamplingComparison(decimal First, decimal Last, decimal Difference,
    SamplingCellReference FirstCell, SamplingCellReference LastCell);
public sealed record SamplingAnalysisResult(string Method, IReadOnlyList<string> Constraints, SamplingAnalysisRequest Criteria,
    string ExtractorVersion, string SourceId,
    string GroupValue, IReadOnlyList<SamplingCellReference> GroupCells,
    string IntervalUnit, string ValueUnit, string NumberFormat, int MaxRows, decimal? AnomalyMinimum, decimal? AnomalyMaximum, IReadOnlyList<SamplingGap> Gaps,
    IReadOnlyList<SamplingMissingValue> MissingValues, IReadOnlyList<SamplingAnomaly> Anomalies, IReadOnlyList<SamplingSequenceBreak> SequenceBreaks,
    SamplingComparison? Comparison)
{
    public string? ExtractionKey { get; init; }
}
