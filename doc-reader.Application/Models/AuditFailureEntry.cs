namespace doc_reader.Application.Models;

// Contains no request bodies, exception messages or headers. ID is stable across retries.
public sealed record AuditFailureEntry(Guid Id, Guid? ActorUserId, string RequestId, DateTime OccurredAtUtc);
