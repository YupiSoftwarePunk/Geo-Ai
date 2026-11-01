using doc_reader.Application.Models;
using doc_reader.Domain.Entities;

namespace doc_reader.Application.Contracts;

public interface IAgentDocumentStore
{
    Task<IReadOnlyList<Document>> ReadableAsync(Guid userId, Guid versionId, CancellationToken token);
    Task EnsureReadableAsync(Guid userId, Guid versionId, IReadOnlyCollection<Guid> ids, CancellationToken token);
    Task ValidateAsync(Guid userId, Guid versionId, IReadOnlyList<SourceDocument> documents, CancellationToken token);
}
