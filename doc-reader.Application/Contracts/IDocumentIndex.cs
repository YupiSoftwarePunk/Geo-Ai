using doc_reader.Application.Models;
namespace doc_reader.Application.Contracts;

public interface IDocumentIndex
{
    Task<int> IndexAsync(SourceDocument document, Func<CancellationToken, Task> validate, CancellationToken token);
    Task RemoveAsync(Guid documentId, Func<CancellationToken, Task> validate, CancellationToken token);
}
