using System.Net;
using System.Text.Json;
using doc_reader.Application.Contracts;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.AI;
using doc_reader.Infrastructure.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Host = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

public sealed class ConversationContextHttpTests
{
    [Theory]
    [InlineData("chat")]
    [InlineData("stream")]
    [InlineData("agent")]
    [InlineData("query")]
    public async Task OversizedInputHasSafe400AndTerminalFailedStateAndNextRequestSucceeds(string channel)
    {
        using var model = new ConversationContextTests.Model();
        var pipeline = new RagPipeline(BackendOptions.Read(new ConfigurationBuilder().Build(), Path.GetTempPath()), model);
        var agent = new InferenceErrorHttpTests.AgentStore();
        await using var host = await Host.StartAsync(configureServices: services =>
        {
            services.AddSingleton<IAnswerGenerator>(pipeline); services.AddSingleton<IAgentAnswerGenerator>(pipeline);
            services.AddSingleton<IAgentMessageStore>(agent);
        });
        await host.LoginAsync("user");
        var path = channel == "query" ? "/query" : channel == "agent" ? $"/api/agent-chats/{agent.Conversation.Chat.Id}/messages"
            : $"/api/chats/{(await host.CreateChatAsync()).Id}/messages";
        if (channel == "stream") host.Client.DefaultRequestHeaders.Accept.ParseAdd("application/x-ndjson");
        using var response = await host.SendAsync(HttpMethod.Post, path, JsonSerializer.Serialize(new { prompt = "PRIVATE_PROMPT" + new string('я', 3000), useDocuments = false }));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        using var body = JsonDocument.Parse(text);
        Assert.Equal("context_limit_exceeded", body.RootElement.GetProperty("code").GetString());
        Assert.Equal(host.RequestId, body.RootElement.GetProperty("requestId").GetString());
        Assert.DoesNotContain("PRIVATE_PROMPT", text); Assert.DoesNotContain("StackTrace", text);
        Assert.Equal(0, model.GenerationCalls); Assert.Equal(0, model.EmbedCalls);
        if (channel != "query")
        {
            var messages = channel == "agent" ? agent.Messages : host.State.Messages;
            Assert.Equal(ChatMessageStatus.Failed, Assert.Single(messages, message => message.Role == ChatMessageRole.Assistant).Status);
            Assert.DoesNotContain(messages, message => message.Status == ChatMessageStatus.Pending);
        }
        using var recovery = await host.SendAsync(HttpMethod.Post, path, """{"prompt":"Привет","useDocuments":false}""");
        Assert.Equal(HttpStatusCode.OK, recovery.StatusCode);
        Assert.Equal(1, model.GenerationCalls);
    }
}
