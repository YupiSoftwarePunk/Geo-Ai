namespace doc_reader.Domain.Entities;

public sealed class GroupMembership
{
    public Guid GroupId { get; set; }
    public Guid UserId { get; set; }
    public DateTime AddedAtUtc { get; set; } = DateTime.UtcNow;
}
