using doc_reader.Application.Models;

namespace doc_reader.Application.Contracts;

public interface IDocumentContentReader
{
    Task<DocumentContentSnapshot> ReadAsync(string relativePath, CancellationToken token);

    // Readers that can identify the boundary report it immediately before splitting.
    Task<DocumentContentSnapshot> ReadAsync(string relativePath, Func<CancellationToken, Task> beforeChunking, CancellationToken token) =>
        ReadAsync(relativePath, token);
}
