using doc_reader.Application.Models;

namespace doc_reader.Application.Exceptions;

public sealed class DocumentExtractionException(DocumentExtractionResult result)
    : InvalidOperationException("The document text could not be extracted safely.")
{
    public ExtractionOutcome Outcome { get; } = result.Outcome;
    public IReadOnlyList<ExtractionError> Errors { get; } = result.Errors;
}
