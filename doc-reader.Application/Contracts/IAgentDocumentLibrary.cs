using doc_reader.Application.Models;
using doc_reader.Domain.Entities;

namespace doc_reader.Application.Contracts;

public interface IAgentDocumentLibrary
{
    Task<IReadOnlyList<SourceDocument>> LoadAsync(Guid versionId, CancellationToken token);
    Task<IReadOnlyList<SourceDocument>> LoadSelectedAsync(Guid versionId, IReadOnlyCollection<Guid> ids,
        int maxFragments, int maxCharacters, CancellationToken token) => throw new doc_reader.Application.Exceptions.FeatureNotConfiguredException();
    Task ValidateAsync(Guid versionId, IReadOnlyList<SourceDocument> documents, CancellationToken token);
    Task ValidateHistoryAsync(Guid versionId, IReadOnlyList<ChatMessage> messages, CancellationToken token);
    Task<IReadOnlyList<ChatMessage>> FilterHistoryAsync(Guid versionId, IReadOnlyList<ChatMessage> messages, CancellationToken token);
}
