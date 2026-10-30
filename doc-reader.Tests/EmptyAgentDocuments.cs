using doc_reader.Application.Contracts;
using doc_reader.Application.Models;
using doc_reader.Domain.Entities;

namespace doc_reader.Tests;

// Only isolated tests without document resources; HTTP integration uses the real scoped library.
internal sealed class EmptyAgentDocuments : IAgentDocumentLibrary
{
    public Task<IReadOnlyList<SourceDocument>> LoadAsync(Guid version, CancellationToken token) => Task.FromResult<IReadOnlyList<SourceDocument>>([]);
    public Task ValidateAsync(Guid version, IReadOnlyList<SourceDocument> documents, CancellationToken token) => Task.CompletedTask;
    public Task ValidateHistoryAsync(Guid version, IReadOnlyList<ChatMessage> messages, CancellationToken token) => Task.CompletedTask;
    public Task<IReadOnlyList<ChatMessage>> FilterHistoryAsync(Guid version, IReadOnlyList<ChatMessage> messages, CancellationToken token) => Task.FromResult(messages);
}
