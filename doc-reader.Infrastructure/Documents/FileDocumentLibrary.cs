using doc_reader.Application.Models;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;

namespace doc_reader.Infrastructure.Documents;

public sealed class FileDocumentLibrary : IDocumentLibrary
{
    public IReadOnlyList<string> SupportedExtensions => DocumentLoader.GetSupportedExtensions();
    // The legacy shared directory has no document-level owner/ACL metadata.
    // Do not disclose its contents until a permission-filtered catalog replaces this adapter.
    public Task<IReadOnlyList<SourceDocument>> LoadAsync(CancellationToken cancellationToken) =>
        throw new ResourceAccessDeniedException();
}
