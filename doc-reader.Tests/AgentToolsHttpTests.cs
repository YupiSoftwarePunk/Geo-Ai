using System.Net;
using System.Net.Http.Json;
using doc_reader.Api.Controllers;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Host = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

public sealed class AgentToolsHttpTests
{
    [Fact]
    public async Task EndpointRequiresSessionCsrfConfirmationAndAccess()
    {
        var access = new Access();
        await using var host = await Host.StartAsync(configureServices: services => services.AddSingleton<IToolAccessValidator>(access));
        var url = $"/api/agent-chats/{Guid.NewGuid()}/tools/calculator";
        const string valid = """{"confirmed":true,"arguments":{"operation":"add","left":2,"right":3}}""";
        using (var anonymous = await host.SendAsync(HttpMethod.Post, url, valid)) Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        await host.LoginAsync("user");
        using (var csrf = await host.SendAsync(HttpMethod.Post, url, valid, csrf: false)) Assert.Equal(HttpStatusCode.BadRequest, csrf.StatusCode);
        using (var unconfirmed = await host.SendAsync(HttpMethod.Post, url, """{"confirmed":false,"arguments":{"operation":"add","left":2,"right":3}}"""))
            Assert.Equal(HttpStatusCode.Forbidden, unconfirmed.StatusCode);
        Assert.Equal(0, access.Calls);
        using (var ok = await host.SendAsync(HttpMethod.Post, url, valid))
        {
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            var body = await ok.Content.ReadFromJsonAsync<AgentToolsController.ToolResponse>();
            Assert.Equal(5m, body!.Result.GetDecimal());
        }
        access.Denied = true;
        using (var denied = await host.SendAsync(HttpMethod.Post, url, valid)) Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    private sealed class Access : IToolAccessValidator
    {
        public bool Denied { get; set; }
        public int Calls { get; private set; }
        public Task ValidateAsync(Guid userId, Guid sessionId, Guid chatId, string toolName, CancellationToken token)
        {
            Calls++;
            if (Denied) throw new ResourceAccessDeniedException();
            return Task.CompletedTask;
        }
    }
}
