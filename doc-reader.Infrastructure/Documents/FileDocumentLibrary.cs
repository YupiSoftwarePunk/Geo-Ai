using doc_reader.Application.Models;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Domain.Entities;
using doc_reader.Application.DTO.Documents;
using doc_reader.Application.Services;

namespace doc_reader.Infrastructure.Documents;

public sealed class FileDocumentLibrary(IDocumentCatalogStore store, IDocumentContentReader reader, ICurrentUser currentUser) : IDocumentLibrary
{
    public IReadOnlyList<string> SupportedExtensions => DocumentLoader.GetSupportedExtensions();
    public async Task<IReadOnlyList<SourceDocument>> LoadAsync(CancellationToken cancellationToken)
    {
        var userId = currentUser.UserId;
        var rows = await store.ReadableAsync(userId, cancellationToken);
        if (rows.Count == 0) throw new ResourceAccessDeniedException();
        var documents = new List<SourceDocument>();
        foreach (var row in rows)
        {
            await store.ValidateAsync(userId, [new SourceDocument(row.RelativePath, "", row.Id, row.ContentHash, row.AccessVersion, userId)], cancellationToken);
            var content = await reader.ReadAsync(row.RelativePath, cancellationToken);
            if (row.ContentHash != content.ContentHash || row.ExtractionKey is not null && row.ExtractionKey != content.ExtractionKey)
                throw new ResourceAccessDeniedException();
            if (!string.IsNullOrWhiteSpace(content.Text)) documents.Add(new(row.RelativePath, content.Text, row.Id, content.ContentHash, row.AccessVersion, userId,
                content.Fragments.Select(fragment => fragment.Text).ToArray()));
        }
        if (documents.Count > 0) await ValidateAsync(documents, cancellationToken);
        return documents;
    }

    public Task ValidateAsync(IReadOnlyList<SourceDocument> documents, CancellationToken token) =>
        store.ValidateAsync(currentUser.UserId, documents, token);

    public async Task EnsureHistoryReadableAsync(IReadOnlyList<ChatMessage> messages, CancellationToken token)
    {
        await GetDocumentLinksAsync(messages, token);
    }

    public async Task<IReadOnlyDictionary<long, IReadOnlyList<DocumentLinkResponse>>> GetDocumentLinksAsync(IReadOnlyList<ChatMessage> messages, CancellationToken token)
    {
        if (messages.Any(LegacyDocumentMessage)) throw new ResourceAccessDeniedException();
        var ids = References(messages);
        if (ids.Contains(Guid.Empty)) throw new ResourceAccessDeniedException();
        var documents = ids.Length == 0 ? [] : await store.ReadReferenceDocumentsAsync(currentUser.UserId, ids, token);
        if (documents.Count != ids.Length) throw new ResourceAccessDeniedException();
        return messages.ToDictionary(message => message.Id, message =>
        {
            var references = message.DocumentReferences.Select(reference => reference.DocumentId).ToHashSet();
            var scope = documents.Where(document => references.Contains(document.Id)).ToArray();
            if (message.Sources.Any(source => !scope.Any(document => document.RelativePath == source))) throw new ResourceAccessDeniedException();
            // Dependencies inherited from context remain protected even when this turn did not search documents.
            return (IReadOnlyList<DocumentLinkResponse>)scope.Select(document => new DocumentLinkResponse(document.Id, DocumentLinks.DisplayName(document.RelativePath))).ToArray();
        });
    }

    public async Task<IReadOnlyList<ChatMessage>> FilterHistoryAsync(IReadOnlyList<ChatMessage> messages, CancellationToken token)
    {
        var result = new List<ChatMessage>();
        foreach (var message in messages)
        {
            if (LegacyDocumentMessage(message)) break;
            try { await EnsureHistoryReadableAsync([message], token); result.Add(message); }
            catch (ResourceAccessDeniedException) { /* A revoked source must not become model context. */ }
        }
        return result;
    }

    private static bool LegacyDocumentMessage(ChatMessage message) => !message.DocumentAccessTracked && (message.UsedDocuments || message.Sources.Length > 0);
    private static Guid[] References(IEnumerable<ChatMessage> messages) => messages.SelectMany(message => message.DocumentReferences).Select(reference => reference.DocumentId).Distinct().ToArray();
}
