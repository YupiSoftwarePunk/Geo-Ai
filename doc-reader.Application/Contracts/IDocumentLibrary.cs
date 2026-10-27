using doc_reader.Application.Models;
using doc_reader.Domain.Entities;

namespace doc_reader.Application.Contracts;

public interface IDocumentLibrary
{
    IReadOnlyList<string> SupportedExtensions { get; }
    Task<IReadOnlyList<SourceDocument>> LoadAsync(CancellationToken cancellationToken);
    Task ValidateAsync(IReadOnlyList<SourceDocument> documents, CancellationToken token);
    Task EnsureHistoryReadableAsync(IReadOnlyList<ChatMessage> messages, CancellationToken token);
    Task<IReadOnlyList<ChatMessage>> FilterHistoryAsync(IReadOnlyList<ChatMessage> messages, CancellationToken token);
}
