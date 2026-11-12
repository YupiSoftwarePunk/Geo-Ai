namespace doc_reader.Domain.Entities;

public enum AgentState { Draft, Active, Disabled }

// A full configuration snapshot. New edits append a version; historical grants do not authorize access.
public sealed class AgentVersion
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AgentId { get; set; }
    public long Number { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public AgentState Status { get; set; }
    public string SystemInstructions { get; set; } = "";
    public bool RequiresDocumentGrounding { get; set; }
    public string Model { get; set; } = "";
    public int? ContextTokens { get; set; }
    public double? Temperature { get; set; }
    public int? MaxOutputTokens { get; set; }
    public string[] AllowedTools { get; set; } = [];
    public string ResponseFormat { get; set; } = "";
    public Guid[] UserIds { get; set; } = [];
    public Guid[] GroupIds { get; set; } = [];
    public Guid UpdatedByUserId { get; set; }
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public ICollection<AgentVersionKnowledgeSource> KnowledgeSources { get; set; } = [];
}

public sealed class AgentVersionKnowledgeSource
{
    public Guid AgentVersionId { get; set; }
    public Guid KnowledgeSourceId { get; set; }
}
