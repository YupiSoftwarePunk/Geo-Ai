namespace doc_reader.Domain.Entities;

public sealed class AuditUserAccess
{
    public Guid AuditEventId { get; set; }
    public Guid UserId { get; set; }
}

public sealed class AuditGroupAccess
{
    public Guid AuditEventId { get; set; }
    public Guid GroupId { get; set; }
}
