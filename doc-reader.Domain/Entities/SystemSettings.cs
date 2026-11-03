namespace doc_reader.Domain.Entities;

public sealed class SystemSettings
{
    public int Id { get; set; } = 1;
    public long? MaxFileSizeBytes { get; set; }
    public int? ModelTimeoutSeconds { get; set; }
    public int? MaxConcurrentJobs { get; set; }
    public long Revision { get; set; } = 1;
}
