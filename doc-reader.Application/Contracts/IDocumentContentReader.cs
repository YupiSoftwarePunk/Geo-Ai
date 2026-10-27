using doc_reader.Application.Models;

namespace doc_reader.Application.Contracts;

public interface IDocumentContentReader
{
    Task<(string Text, string ContentHash)> ReadAsync(string relativePath, CancellationToken token);
}
