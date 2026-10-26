using doc_reader.Application.Models;

namespace doc_reader.Application.Contracts;

public interface IDocumentLibrary
{
    IReadOnlyList<string> SupportedExtensions { get; }
    Task<IReadOnlyList<SourceDocument>> LoadAsync(CancellationToken cancellationToken);
}
