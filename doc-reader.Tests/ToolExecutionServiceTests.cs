using System.Text.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Services;
using Xunit;

namespace doc_reader.Tests;

public sealed class ToolExecutionServiceTests
{
    private static JsonElement ValidArguments() => JsonSerializer.SerializeToElement(new { operation = "add", left = 2, right = 3 });

    [Fact]
    public async Task SamplingWaitsForChatAndRechecksAccessBeforeExecuting()
    {
        var chat = Guid.NewGuid();
        var handler = new TestHandler { Name = "sampling_analysis" };
        var access = new Access { RejectOnCall = 2 };
        var service = new ToolExecutionService(new User(), access, new ToolCatalog([handler]));
        using var lease = await ChatMessageLock.Shared.AcquireAsync(chat, default);
        var pending = service.ExecuteConfirmedAsync(chat, "sampling_analysis", ValidArguments(), true, default);
        Assert.False(pending.IsCompleted);
        Assert.Equal(0, handler.Calls);
        lease.Dispose();
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => pending);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task ConfirmedCalculatorChecksAccessBeforeAndAfterCalculation()
    {
        var access = new Access();
        var service = new ToolExecutionService(new User(), access);
        Assert.Equal(5m, (await service.ExecuteConfirmedAsync(Guid.NewGuid(), "calculator", ValidArguments(), true, default)).GetDecimal());
        Assert.Equal(2, access.Calls);
    }

    [Theory]
    [InlineData(false, "calculator")]
    [InlineData(true, "execute_command")]
    [InlineData(true, "make_payment")]
    [InlineData(true, "Calculator")]
    public async Task UnconfirmedAndUnknownToolsAreRejectedBeforeAccessOrExecution(bool confirmed, string name)
    {
        var access = new Access();
        var service = new ToolExecutionService(new User(), access);
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => service.ExecuteConfirmedAsync(Guid.NewGuid(), name, ValidArguments(), confirmed, default));
        Assert.Equal(0, access.Calls);
    }

    [Fact]
    public async Task AccessRevokedBeforeReturningResultFailsClosed()
    {
        var access = new Access { RejectOnCall = 2 };
        var service = new ToolExecutionService(new User(), access);
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => service.ExecuteConfirmedAsync(Guid.NewGuid(), "calculator", ValidArguments(), true, default));
        Assert.Equal(2, access.Calls);
    }

    [Fact]
    public async Task InvalidArgumentsAreRejectedAfterAuthorization()
    {
        var access = new Access();
        var service = new ToolExecutionService(new User(), access);
        var arguments = JsonSerializer.SerializeToElement(new { operation = "divide", left = 1, right = 0 });
        await Assert.ThrowsAsync<ArgumentException>(() => service.ExecuteConfirmedAsync(Guid.NewGuid(), "calculator", arguments, true, default));
        Assert.Equal(1, access.Calls);
    }

    [Fact]
    public async Task RegisteredToolUsesTheSameAuthorizationAndConfirmationAsCalculator()
    {
        var access = new Access();
        var handler = new TestHandler();
        var service = new ToolExecutionService(new User(), access, new ToolCatalog([handler]));
        var result = await service.ExecuteConfirmedAsync(Guid.NewGuid(), "test_tool", ValidArguments(), true, default);
        Assert.Equal("ok", result.GetString());
        Assert.Equal(1, handler.Calls);
        Assert.Equal(2, access.Calls);
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => service.ExecuteConfirmedAsync(Guid.NewGuid(), "test_tool", ValidArguments(), false, default));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task RegisteredToolCannotRunWhenAgentAccessIsDenied()
    {
        var handler = new TestHandler();
        var service = new ToolExecutionService(new User(), new Access { RejectOnCall = 1 }, new ToolCatalog([handler]));
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => service.ExecuteConfirmedAsync(Guid.NewGuid(), "test_tool", ValidArguments(), true, default));
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public void DuplicateToolNamesAreRejectedAtStartup()
    {
        Assert.Throws<ArgumentException>(() => new ToolCatalog([new TestHandler(), new TestHandler()]));
    }

    [Theory]
    [InlineData("execute_command")]
    [InlineData("MAKE_PAYMENT")]
    [InlineData("change_plc")]
    [InlineData("change_journal_entries")]
    [InlineData("send_document")]
    public void ForbiddenToolsCannotBeRegistered(string name)
    {
        Assert.Throws<ArgumentException>(() => new ToolCatalog([new TestHandler { Name = name }]));
    }

    private sealed class TestHandler : IToolHandler
    {
        public string Name { get; init; } = "test_tool";
        public int Calls { get; private set; }
        public Task<JsonElement> ExecuteAsync(JsonElement arguments, ToolExecutionContext context, CancellationToken token)
        { Calls++; return Task.FromResult(JsonSerializer.SerializeToElement("ok")); }
    }

    private sealed class User : ICurrentUser
    {
        public Guid UserId { get; } = Guid.NewGuid();
        public Guid SessionId { get; } = Guid.NewGuid();
    }

    private sealed class Access : IToolAccessValidator
    {
        public int Calls { get; private set; }
        public int RejectOnCall { get; init; }
        public Task ValidateAsync(Guid userId, Guid sessionId, Guid chatId, string toolName, CancellationToken token)
        {
            if (++Calls == RejectOnCall) throw new ResourceAccessDeniedException();
            return Task.CompletedTask;
        }
    }
}
