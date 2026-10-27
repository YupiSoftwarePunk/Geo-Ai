using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;

namespace doc_reader.Infrastructure.Documents;

public sealed class DocumentScopeValidator(IServiceScopeFactory scopes) : IDocumentScopeValidator
{
    public async Task ValidateAsync(IReadOnlyList<SourceDocument> documents, CancellationToken token)
    {
        var userId = documents.FirstOrDefault()?.RequestedByUserId;
        if (userId is null || documents.Any(document => document.RequestedByUserId != userId)) throw new ResourceAccessDeniedException();
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IDocumentCatalogStore>().ValidateAsync(userId.Value, documents, token);
    }
}
