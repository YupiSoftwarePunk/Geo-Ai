namespace doc_reader.Domain.Entities;

public sealed class MessageDocumentReference
{
    public long MessageId { get; set; }
    public Guid DocumentId { get; set; }
}
