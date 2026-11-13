using System.ComponentModel.DataAnnotations;

namespace doc_reader.Application.Models;

public sealed class AuditEventFilter
{
    public DateTimeOffset? FromUtc { get; init; }
    public DateTimeOffset? ToUtc { get; init; }
    public Guid? ActorUserId { get; init; }
    [RegularExpression("^(authentication|configuration|access|document|error)$")]
    public string? Category { get; init; }
    public bool IsEmpty => FromUtc is null && ToUtc is null && ActorUserId is null && Category is null;
    public void Validate()
    {
        if (ActorUserId == Guid.Empty || FromUtc > ToUtc || Category is not (null or "authentication" or "configuration" or "access" or "document" or "error"))
            throw new ArgumentException("Invalid audit filter.");
    }
}
