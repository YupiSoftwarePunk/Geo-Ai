using doc_reader.Application.Exceptions;
using doc_reader.Application.Options;
using Xunit;

namespace doc_reader.Tests;

public sealed class PromptInputLimitsTests
{
    [Fact]
    public void Utf8BytesAndReservedOutputAreCheckedBeforeInference()
    {
        var limits = new PromptInputLimits(16, 4, 2);
        limits.Validate("1234567890");
        Assert.Throws<ContextLimitExceededException>(() => limits.Validate("12345678901"));
        Assert.Throws<ContextLimitExceededException>(() => limits.Validate("кернкерн"));
        Assert.Throws<ContextLimitExceededException>(() => limits.Validate("x", 17));
        Assert.Throws<ContextLimitExceededException>(() => limits.Validate("x", 6));
        Assert.Throws<ContextLimitExceededException>(() => limits.Validate("x", 10, 8));
    }

    [Fact]
    public void AgentOutputCannotExceedConfiguredMaximumEvenWhenItFitsTheWindow()
    {
        var limits = new PromptInputLimits(100, 10, 5);
        limits.Validate("x", 50, 10);
        Assert.Throws<ContextLimitExceededException>(() => limits.Validate("x", 50, 11));
    }
}
