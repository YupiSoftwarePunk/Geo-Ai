using doc_reader.Application.Models;

namespace doc_reader.Application.Contracts;

public interface IDocumentFileReader
{
    Task<DocumentFileSnapshot?> ReadAsync(string relativePath, CancellationToken token);
    async Task<string?> ReadHashAsync(string relativePath, CancellationToken token) =>
        (await ReadAsync(relativePath, token))?.ContentHash;
}
