using System.Text.Json.Serialization;

namespace doc_reader.Contracts.Draft;

[JsonConverter(typeof(ContractEnumConverter<ProcessingStatus>))]
public enum ProcessingStatus
{
    [JsonStringEnumMemberName("queued")] Queued,
    [JsonStringEnumMemberName("processing")] Processing,
    [JsonStringEnumMemberName("succeeded")] Succeeded,
    [JsonStringEnumMemberName("succeeded_with_warnings")] SucceededWithWarnings,
    [JsonStringEnumMemberName("failed")] Failed
}

// A processing result, not the HTTP error envelope (defined in the next BE-02 subtask).
public sealed record ProcessingIssue(string Code, string Message);

public sealed record DocumentResponse(
    Guid Id,
    string FileName,
    string SourceFileId,
    string MediaType,
    long SizeBytes,
    DateTimeOffset ModifiedAtUtc,
    Guid OwnerId,
    string? Version,
    string ContentHash,
    bool IsEnabled,
    ProcessingStatus Status,
    Guid? LastJobId,
    IReadOnlyList<ProcessingIssue> Warnings,
    ProcessingIssue? Failure);

public sealed record DocumentAdministrationResponse(DocumentResponse Document, AccessPolicy Access);

// This describes document registration metadata, not a binary upload protocol.
public sealed record RegisterDocumentRequest(
    string SourceFileId,
    IReadOnlyList<Guid> KnowledgeSourceIds,
    AccessPolicy Access);

public sealed record SetDocumentEnabledRequest(bool IsEnabled);
public sealed record SetDocumentAccessRequest(AccessPolicy Access);

[JsonConverter(typeof(ContractEnumConverter<JobKind>))]
public enum JobKind
{
    [JsonStringEnumMemberName("document_indexing")] DocumentIndexing
}

public sealed record ProcessingJobResponse(
    Guid Id,
    JobKind Kind,
    Guid DocumentId,
    ProcessingStatus Status,
    int Attempt,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? StartedAtUtc,
    DateTimeOffset? FinishedAtUtc,
    IReadOnlyList<ProcessingIssue> Warnings,
    ProcessingIssue? Failure);

public sealed record RetryProcessingJobRequest(Guid JobId);
