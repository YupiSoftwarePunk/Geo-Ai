using System.Text.Json;
using doc_reader.Application.Services;
using Xunit;

namespace doc_reader.Tests;

public sealed class CalculatorToolTests
{
    [Theory]
    [InlineData("add", 7, 2, 9)]
    [InlineData("subtract", 7, 2, 5)]
    [InlineData("multiply", 7, 2, 14)]
    [InlineData("divide", 8, 2, 4)]
    public void CalculatesOnlySupportedOperations(string operation, int left, int right, int expected)
    {
        var arguments = JsonSerializer.SerializeToElement(new { operation, left, right });
        Assert.Equal((decimal)expected, CalculatorTool.Calculate(arguments));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{\"operation\":\"divide\",\"left\":1,\"right\":0}")]
    [InlineData("{\"operation\":\"exec\",\"left\":1,\"right\":2}")]
    [InlineData("{\"operation\":\"add\",\"left\":\"1\",\"right\":2}")]
    [InlineData("{\"operation\":\"add\",\"left\":1}")]
    [InlineData("{\"operation\":\"add\",\"left\":1,\"right\":2,\"command\":\"whoami\"}")]
    [InlineData("{\"operation\":\"add\",\"left\":1,\"left\":2,\"right\":2}")]
    [InlineData("{\"operation\":\"add\",\"left\":79228162514264337593543950335,\"right\":1}")]
    public void RejectsInvalidArguments(string json)
    {
        using var document = JsonDocument.Parse(json);
        Assert.Throws<ArgumentException>(() => CalculatorTool.Calculate(document.RootElement));
    }
}
