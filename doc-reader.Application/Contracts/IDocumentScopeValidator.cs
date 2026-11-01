using doc_reader.Application.Models;

namespace doc_reader.Application.Contracts;

public interface IDocumentScopeValidator
{
    Task ValidateAsync(IReadOnlyList<SourceDocument> documents, CancellationToken token);
}
