namespace doc_reader.Application.Exceptions;

public sealed class AccessStateConflictException() : Exception("The administrative state has changed.");
