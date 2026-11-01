namespace doc_reader.Application.Exceptions;

public enum InferenceTimeoutStage { Queue, Request, Runtime }

public sealed class InferenceTimeoutException(InferenceTimeoutStage stage) : Exception("Local inference time limit was exceeded.")
{
    public InferenceTimeoutStage Stage { get; } = stage;
}
