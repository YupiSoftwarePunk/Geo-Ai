namespace doc_reader.Application.Exceptions;

public sealed class InferenceOverloadedException() : Exception("Local inference capacity is exhausted.");
