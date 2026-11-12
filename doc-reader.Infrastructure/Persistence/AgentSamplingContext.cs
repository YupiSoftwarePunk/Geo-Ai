namespace doc_reader.Infrastructure.Persistence;

public sealed class AgentSamplingContext
{
    public Guid ChatId { get; set; }
    public Guid DocumentId { get; set; }
    public string ContentHash { get; set; } = "";
    public string? ExtractionKey { get; set; }
    public string Result { get; set; } = "";
}
