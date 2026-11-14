namespace doc_reader.Application.Contracts;

// The caller must authorize and serialize the deletion before invoking the storage adapter.
public interface IDocumentSourceDeleter
{
    bool IsSupported { get; }
    Task DeleteIfUnchangedAsync(string relativePath, string expectedContentHash, CancellationToken token);
}
