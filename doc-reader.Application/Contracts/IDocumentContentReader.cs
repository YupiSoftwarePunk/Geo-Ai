using doc_reader.Application.Models;

namespace doc_reader.Application.Contracts;

public interface IDocumentContentReader
{
    Task<DocumentContentSnapshot> ReadAsync(string relativePath, CancellationToken token);
}
