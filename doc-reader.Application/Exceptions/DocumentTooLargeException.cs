namespace doc_reader.Application.Exceptions;

public sealed class DocumentTooLargeException() : Exception("Document exceeds the configured size limit.");
