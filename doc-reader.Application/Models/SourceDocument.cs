namespace doc_reader.Application.Models;

public sealed record SourceDocument(string Source, string Text, Guid? DocumentId = null,
    string? ContentHash = null, long AccessVersion = 0, Guid? RequestedByUserId = null,
    IReadOnlyList<SourceFragment>? Fragments = null, string? ExtractionKey = null, DateTime? ModifiedAtUtc = null,
    bool RequireExtractionKey = false,
    DocumentIndexAccessSnapshot? IndexAccess = null, Guid? VersionFamilyId = null);

// Informational snapshot only; authorization always uses current PostgreSQL data.
public sealed record DocumentIndexAccessSnapshot(Guid OwnerId, IReadOnlyList<Guid> UserIds,
    IReadOnlyList<Guid> GroupIds, IReadOnlyList<Guid> KnowledgeSourceIds)
{
    public static DocumentIndexAccessSnapshot From(doc_reader.Domain.Entities.Document document) => new(
        document.OwnerId,
        document.Users.Select(item => item.UserId).Distinct().Order().ToArray(),
        document.Groups.Select(item => item.GroupId).Distinct().Order().ToArray(),
        document.KnowledgeSources.Select(item => item.KnowledgeSourceId).Distinct().Order().ToArray());
}
