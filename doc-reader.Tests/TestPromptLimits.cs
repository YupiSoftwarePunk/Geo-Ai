using doc_reader.Application.Options;

namespace doc_reader.Tests;

internal static class TestPromptLimits
{
    // Synthetic values for unit and integration fixtures only.
    internal static PromptInputLimits Default { get; } = new(65536, 512, 256);
    internal static PromptInputLimits AgentModels { get; } = Default with { OutputTokens = 2048 };
}
