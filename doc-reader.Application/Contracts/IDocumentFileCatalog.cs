using doc_reader.Application.DTO.Documents;
using doc_reader.Application.Models;

namespace doc_reader.Application.Contracts;

public interface IDocumentFileCatalog
{
    Task<IReadOnlyList<ServerDocumentFileResponse>> ListAsync(int offset, int limit, CancellationToken token);
    Task<DocumentFileSelection> ResolveAsync(string sourceFileId, CancellationToken token);
}
