using doc_reader.Domain.Entities;
namespace doc_reader.Application.Exceptions;

public sealed class DocumentIndexException(ProcessingFailure failure) : Exception("Document index operation failed.")
{ public ProcessingFailure Failure { get; } = failure; }
