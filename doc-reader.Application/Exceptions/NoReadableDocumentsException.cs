namespace doc_reader.Application.Exceptions;

public sealed class NoReadableDocumentsException(string message) : Exception(message);
