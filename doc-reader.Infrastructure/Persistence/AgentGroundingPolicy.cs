namespace doc_reader.Infrastructure.Persistence;

// Existence is the immutable, fail-closed policy for an agent across all versions.
public sealed class AgentGroundingPolicy
{
    public Guid AgentId { get; set; }
}
