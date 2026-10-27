namespace doc_reader.Domain.Entities;

public sealed class Document
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OwnerId { get; set; }
    public string RelativePath { get; set; } = "";
    public string ContentHash { get; set; } = "";
    public bool IsEnabled { get; set; } = true;
    public long AccessVersion { get; set; } = 1;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public ICollection<DocumentUserAccess> Users { get; set; } = new List<DocumentUserAccess>();
    public ICollection<DocumentGroupAccess> Groups { get; set; } = new List<DocumentGroupAccess>();
}

public sealed class DocumentUserAccess
{
    public Guid DocumentId { get; set; }
    public Guid UserId { get; set; }
}

public sealed class DocumentGroupAccess
{
    public Guid DocumentId { get; set; }
    public Guid GroupId { get; set; }
}
