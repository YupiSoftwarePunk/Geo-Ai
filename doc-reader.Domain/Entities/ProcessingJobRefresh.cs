namespace doc_reader.Domain.Entities;

// The queued input remains immutable; the published output is bound separately.
public sealed class ProcessingJobRefresh
{
    public Guid JobId { get; set; }
    public string InputContentHash { get; set; } = "";
    public string? ContentHash { get; set; }
    public string? ExtractionKey { get; set; }
    public long? AccessVersion { get; set; }
}
