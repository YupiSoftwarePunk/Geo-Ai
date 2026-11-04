namespace doc_reader.Domain.Entities;

public sealed class ChatMessage
{
    public long Id { get; set; }
    public Guid ChatId { get; set; }
    public Chat Chat { get; set; } = null!;
    public ChatMessageRole Role { get; set; }
    public string Content { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; }
    public bool UsedDocuments { get; set; }
    public int DocumentsSearched { get; set; }
    public string[] Sources { get; set; } = Array.Empty<string>();
    public DocumentFragmentReference[] SourceFragments { get; set; } = [];
    public ChatMessageStatus Status { get; set; }
    public string? Error { get; set; }
    public bool DocumentAccessTracked { get; set; }
    public ICollection<MessageDocumentReference> DocumentReferences { get; set; } = new List<MessageDocumentReference>();
}

public enum ChatMessageRole
{
    User,
    Assistant
}

public enum ChatMessageStatus
{
    Pending,
    Completed,
    Failed
}
