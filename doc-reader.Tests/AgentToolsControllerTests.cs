using System.Text.Json;
using doc_reader.Api.Controllers;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace doc_reader.Tests;

public sealed class AgentToolsControllerTests
{
    [Fact]
    public async Task ConfirmedCalculatorReturnsResultAfterAccessChecks()
    {
        var access = new Access();
        var controller = Controller(access);
        var request = new AgentToolsController.ToolRequest(true, JsonSerializer.SerializeToElement(new { operation = "multiply", left = 2, right = 3 }));
        var response = Assert.IsType<OkObjectResult>(await controller.Execute(Guid.NewGuid(), "calculator", request, default));
        Assert.Equal(6m, Assert.IsType<AgentToolsController.ToolResponse>(response.Value).Result.GetDecimal());
        Assert.Equal(2, access.Calls);
    }

    [Fact]
    public async Task RevokedAccessDoesNotReturnAResult()
    {
        var controller = Controller(new Access { Reject = true });
        var request = new AgentToolsController.ToolRequest(true, JsonSerializer.SerializeToElement(new { operation = "add", left = 1, right = 2 }));
        var response = Assert.IsType<ObjectResult>(await controller.Execute(Guid.NewGuid(), "calculator", request, default));
        Assert.Equal(StatusCodes.Status403Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task ContextLimitIsReturnedAsClientError()
    {
        var controller = Controller(new Access { ContextExceeded = true });
        var request = new AgentToolsController.ToolRequest(true, JsonSerializer.SerializeToElement(new { operation = "add", left = 1, right = 2 }));
        var response = Assert.IsType<ObjectResult>(await controller.Execute(Guid.NewGuid(), "calculator", request, default));
        Assert.Equal(StatusCodes.Status400BadRequest, response.StatusCode);
    }

    private static AgentToolsController Controller(Access access) => new(new ToolExecutionService(new User(), access), null!)
    { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };

    private sealed class User : ICurrentUser
    {
        public Guid UserId { get; } = Guid.NewGuid();
        public Guid SessionId { get; } = Guid.NewGuid();
    }
    private sealed class Access : IToolAccessValidator
    {
        public bool Reject { get; init; }
        public bool ContextExceeded { get; init; }
        public int Calls { get; private set; }
        public Task ValidateAsync(Guid userId, Guid sessionId, Guid chatId, string toolName, CancellationToken token)
        {
            Calls++;
            if (ContextExceeded) throw new ContextLimitExceededException();
            if (Reject) throw new ResourceAccessDeniedException();
            return Task.CompletedTask;
        }
    }
}
