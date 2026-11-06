using doc_reader.Application.Models;

namespace doc_reader.Application.Contracts;

// Pure extraction from an already-read byte snapshot; no NAS access or index writes.
public interface IDocumentTextExtractor
{
    string Version { get; }
    bool Supports(string extension);
    Task<DocumentExtractionResult> ExtractAsync(ExtractionSource source, ReadOnlyMemory<byte> content, CancellationToken token);
}
