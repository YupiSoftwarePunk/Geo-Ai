using doc_reader.Application.Models;

namespace doc_reader.Application.Contracts;

// Extracts structure from a server-provided byte snapshot; does not evaluate formulas or read storage.
public interface ISpreadsheetExtractor
{
    string Version { get; }
    bool Supports(string extension);
    Task<SpreadsheetExtractionResult> ExtractAsync(ExtractionSource source, ReadOnlyMemory<byte> content, CancellationToken token);
}
