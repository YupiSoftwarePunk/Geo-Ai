namespace doc_reader.Application.Exceptions;

public sealed class ProcessingJobConflictException() : Exception("The processing job conflicts with its current state.");
