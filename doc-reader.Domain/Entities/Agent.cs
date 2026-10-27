namespace doc_reader.Domain.Entities;

public sealed class Agent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public ICollection<AgentVersion> Versions { get; set; } = [];
    public ICollection<AgentUserAccess> Users { get; set; } = [];
    public ICollection<AgentGroupAccess> Groups { get; set; } = [];
}

public sealed class AgentUserAccess
{
    public Guid AgentId { get; set; }
    public Guid UserId { get; set; }
}

public sealed class AgentGroupAccess
{
    public Guid AgentId { get; set; }
    public Guid GroupId { get; set; }
}
