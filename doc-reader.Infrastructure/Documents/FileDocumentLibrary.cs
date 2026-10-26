using doc_reader.Infrastructure.Configuration;
using doc_reader.Application.Models;
using doc_reader.Application.Contracts;

namespace doc_reader.Infrastructure.Documents;

public sealed class FileDocumentLibrary(BackendOptions options) : IDocumentLibrary
{
    public IReadOnlyList<string> SupportedExtensions => DocumentLoader.GetSupportedExtensions();
    public Task<IReadOnlyList<SourceDocument>> LoadAsync(CancellationToken cancellationToken) =>
        DocumentLoader.LoadAllAsync(options.Storage.DocumentRoot, cancellationToken);
}
