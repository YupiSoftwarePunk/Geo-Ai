namespace doc_reader.Application.Exceptions;

public sealed class DocumentRegistrationConflictException(bool contentChanged) : Exception("The document path is already registered.")
{
    public bool ContentChanged { get; } = contentChanged;
}
