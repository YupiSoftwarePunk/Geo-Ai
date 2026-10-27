namespace doc_reader.Domain.Entities;

// Logical knowledge catalog, not a storage path or a document read permission.
public sealed class KnowledgeSource
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public bool IsEnabled { get; set; } = true;
    public long ChangeVersion { get; set; } = 1;
    public Guid UpdatedByUserId { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public ICollection<KnowledgeSourceUserAccess> Users { get; set; } = [];
    public ICollection<KnowledgeSourceGroupAccess> Groups { get; set; } = [];
}

public sealed class KnowledgeSourceUserAccess
{
    public Guid KnowledgeSourceId { get; set; }
    public Guid UserId { get; set; }
}

public sealed class KnowledgeSourceGroupAccess
{
    public Guid KnowledgeSourceId { get; set; }
    public Guid GroupId { get; set; }
}
