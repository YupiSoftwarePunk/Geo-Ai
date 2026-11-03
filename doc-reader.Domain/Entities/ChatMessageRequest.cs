namespace doc_reader.Domain.Entities;

public sealed class ChatMessageRequest
{
    public Guid ChatId { get; set; }
    public Guid Key { get; set; }
    public string BodyHash { get; set; } = "";
    public MessageRequestStatus Status { get; set; }
    public long? AssistantMessageId { get; set; }
    public MessageRequestFailure? Failure { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

public enum MessageRequestStatus { Pending, Completed, Failed }
public enum MessageRequestFailure
{
    GenerationFailed, AccessDenied, NoReadableDocuments, ContextLimitExceeded,
    Overloaded, QueueTimeout, DeadlineExceeded, RuntimeTimeout, Unavailable,
    Interrupted, InProgress, Conflict, ResultUnavailable, ChatNotFound, NotFound
}
