namespace doc_reader.Application.Exceptions;

public sealed class ContextLimitExceededException() : Exception("The request does not fit the configured conversation context.");
