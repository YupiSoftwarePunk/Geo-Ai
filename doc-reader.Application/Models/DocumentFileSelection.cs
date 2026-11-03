namespace doc_reader.Application.Models;

// Internal selection for registration, never serialized by an HTTP controller.
public sealed record DocumentFileSelection(string RelativePath, long SizeBytes, DateTime ModifiedAtUtc);
