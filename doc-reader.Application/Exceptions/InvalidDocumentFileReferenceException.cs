namespace doc_reader.Application.Exceptions;

public sealed class InvalidDocumentFileReferenceException() : Exception("The server file reference is invalid.");
public sealed class DocumentFileChangedException() : Exception("The selected server file changed. Select it again.");
