using doc_reader.Application.DTO.Processing;
using doc_reader.Application.DTO.Agents;
namespace doc_reader.Application.DTO.Documents;

public sealed record DocumentResponse(
    Guid Id,
    string? FileName,
    string SourceFileId,
    string? MediaType,
    long? SizeBytes,
    DateTimeOffset? ModifiedAtUtc,
    Guid OwnerId,
    string? Version,
    string ContentHash,
    bool IsEnabled,
    ProcessingStatus? Status,
    Guid? LastJobId,
    IReadOnlyList<ProcessingIssue> Warnings,
    ProcessingIssue? Failure);

public sealed record DocumentAdministrationResponse(DocumentResponse Document, AccessPolicy Access);

public sealed record ServerDocumentFileResponse(string SourceFileId, string FileName, long SizeBytes, DateTimeOffset ModifiedAtUtc);

// This describes document registration metadata, not a binary upload protocol.
public sealed record RegisterDocumentRequest(
    string SourceFileId,
    IReadOnlyList<Guid> KnowledgeSourceIds,
    AccessPolicy Access);

public sealed record SetDocumentEnabledRequest(bool IsEnabled);
public sealed record SetDocumentAccessRequest([System.ComponentModel.DataAnnotations.Required] AccessPolicy Access);
public sealed record SetDocumentSourcesRequest([System.ComponentModel.DataAnnotations.Required] IReadOnlyList<Guid> KnowledgeSourceIds);
