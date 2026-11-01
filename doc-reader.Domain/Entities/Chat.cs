namespace doc_reader.Domain.Entities;

public sealed class Chat
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? UserId { get; set; }
    public Guid? AgentId { get; set; }
    public Guid? AgentVersionId { get; set; }
    public string Title { get; set; } = "New chat";
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public ICollection<ChatMessage> Messages { get; set; } = new List<ChatMessage>();
}
