using doc_reader.Models;

namespace doc_reader.Services.Abstractions;

public interface IDocumentLibrary
{
    IReadOnlyList<string> SupportedExtensions { get; }
    Task<IReadOnlyList<SourceDocument>> LoadAsync(CancellationToken cancellationToken);
}
