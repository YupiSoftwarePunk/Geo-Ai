using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Agents;
using doc_reader.Application.DTO.Chats;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.AI;
using doc_reader.Infrastructure.Authentication;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;
using Host = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresAgentConfigurationApplicationTests
{
    [PostgreSqlFact]
    public async Task HttpEditsApplyWithoutRestartWhilePinnedChatsAndLiveDisableRemainIndependent()
    {
        await using var isolated = await Database.CreateAsync();
        var publisher = User("publisher", "admin"); var reader = User("reader", "user");
        await using (var db = isolated.CreateContext())
        { await db.Database.MigrateAsync(); db.Users.AddRange(publisher, reader); await db.SaveChangesAsync(); }
        using var model = new GenerationAccessTests.SyntheticModel();
        await using var host = await Host.StartAsync(configureServices: services =>
        {
            services.AddScoped(_ => isolated.CreateContext());
            services.AddScoped<IAccountStore, EfAccountStore>();
            services.AddScoped<IAgentConfigurationStore, EfAgentConfigurationStore>();
            services.AddScoped<IAgentChatStore, EfAgentChatStore>();
            services.AddScoped<IAgentMessageStore, EfAgentMessageStore>();
            services.AddSingleton<IAgentAnswerGenerator>(provider => new RagPipeline(
                provider.GetRequiredService<BackendOptions>(), model, provider.GetRequiredService<IDocumentScopeValidator>()));
        });
        async Task Login(string name)
        {
            using var response = await host.SendAsync(HttpMethod.Post, "/api/auth/login",
                JsonSerializer.Serialize(new { username = name, password = "agent-application-test-password" }));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        await Login("publisher");
        var first = PostgresAgentConfigurationTests.Request([reader.Id], [], []) with
        { Model = new("model-one", 4096, 0.2, 256), SystemInstructions = "PRIVATE_INSTRUCTIONS_ONE", ResponseFormat = "FORMAT_ONE" };
        using var created = await host.SendAsync(HttpMethod.Post, "/api/admin/agents", JsonSerializer.Serialize(first));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var agent = (await created.Content.ReadFromJsonAsync<AgentConfigurationResponse>())!;
        var path = "/api/admin/agents/" + agent.Id;
        async Task Save(SaveAgentRequest request)
        {
            using var response = await host.SendAsync(HttpMethod.Put, path, JsonSerializer.Serialize(request));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        async Task<Guid> CreateChat()
        {
            using var response = await host.SendAsync(HttpMethod.Post, "/api/agent-chats", JsonSerializer.Serialize(new { agentId = agent.Id, title = "test" }));
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<AgentChatResponse>())!.Id;
        }
        Task<HttpResponseMessage> Send(Guid chat) => host.SendAsync(HttpMethod.Post, $"/api/agent-chats/{chat}/messages", """{"prompt":"Продолжи ответ","useDocuments":false}""");
        async Task Answer(Guid chat, SaveAgentRequest expected)
        {
            using var response = await Send(chat); Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var payload = JsonDocument.Parse(model.Prompts.Last()); var root = payload.RootElement;
            Assert.Equal(expected.Model.Model, root.GetProperty("model").GetString());
            var settings = root.GetProperty("options");
            Assert.Equal(expected.Model.ContextTokens, settings.GetProperty("num_ctx").GetInt32());
            Assert.Equal(expected.Model.MaxOutputTokens, settings.GetProperty("num_predict").GetInt32());
            Assert.Equal(expected.Model.Temperature, settings.GetProperty("temperature").GetDouble());
            var instructions = root.GetProperty("messages")[0].GetProperty("content").GetString()!;
            Assert.Contains(expected.SystemInstructions, instructions); Assert.Contains(expected.ResponseFormat, instructions);
        }
        await Login("reader");
        using (var visible = await host.SendAsync(HttpMethod.Get, "/api/agents"))
        {
            using var json = JsonDocument.Parse(await visible.Content.ReadAsStringAsync());
            var item = Assert.Single(json.RootElement.EnumerateArray());
            Assert.Equal(agent.Id, item.GetProperty("id").GetGuid());
            Assert.Equal(new[] { "description", "id", "name", "status" }, item.EnumerateObject().Select(property => property.Name).Order());
        }
        using (var forbidden = await host.SendAsync(HttpMethod.Get, path)) await Error(forbidden, 403);
        var oldChat = await CreateChat(); await Answer(oldChat, first);
        var second = first with
        { Name = "updated", Model = new("model-two", 2048, 0.7, 128), SystemInstructions = "PRIVATE_INSTRUCTIONS_TWO", ResponseFormat = "FORMAT_TWO", AllowedTools = [] };
        await Login("publisher"); await Save(second);
        await Login("reader");
        var newChat = await CreateChat(); await Answer(newChat, second); await Answer(oldChat, first);
        await using (var db = isolated.CreateContext())
        {
            var bindings = await db.Chats.Join(db.AgentVersions, chat => chat.AgentVersionId, version => version.Id,
                (chat, version) => new { chat.Id, version.Number }).ToArrayAsync();
            Assert.Equal(1, bindings.Single(item => item.Id == oldChat).Number);
            Assert.Equal(2, bindings.Single(item => item.Id == newChat).Number);
        }
        var calls = model.GenerationCalls;
        await Login("publisher"); await Save(second with { Status = AgentStatus.Disabled });
        await Login("reader");
        using (var list = await host.SendAsync(HttpMethod.Get, "/api/agents")) Assert.Empty((await list.Content.ReadFromJsonAsync<AgentResponse[]>())!);
        using (var detail = await host.SendAsync(HttpMethod.Get, "/api/agents/" + agent.Id)) await Error(detail, 404);
        using (var create = await host.SendAsync(HttpMethod.Post, "/api/agent-chats", JsonSerializer.Serialize(new { agentId = agent.Id }))) await Error(create, 404);
        foreach (var chat in new[] { oldChat, newChat })
        {
            using var send = await Send(chat); await Error(send, 404);
            using var archive = await host.SendAsync(HttpMethod.Get, $"/api/agent-chats/{chat}/messages");
            Assert.Equal(HttpStatusCode.OK, archive.StatusCode);
        }
        Assert.Equal(calls, model.GenerationCalls);
        // Active status alone must not restore a removed assignment.
        await Login("publisher"); await Save(second with { Access = new([], []) });
        await Login("reader");
        using (var denied = await Send(oldChat)) await Error(denied, 404);
        using (var list = await host.SendAsync(HttpMethod.Get, "/api/agents")) Assert.Empty((await list.Content.ReadFromJsonAsync<AgentResponse[]>())!);
        Assert.Equal(calls, model.GenerationCalls);
        await Login("publisher");
        using (var assigned = await host.SendAsync(HttpMethod.Put, path + "/access", JsonSerializer.Serialize(new { access = new { userIds = new[] { reader.Id }, groupIds = Array.Empty<Guid>() } })))
            Assert.Equal(HttpStatusCode.OK, assigned.StatusCode);
        await Login("reader"); await Answer(oldChat, first); await Answer(newChat, second);
        var currentChat = await CreateChat();
        // Disable via HTTP after model entry: discard the generated answer and retain a terminal failure.
        model.OnGenerate = async () => { await Login("publisher"); await Save(second with { Status = AgentStatus.Disabled }); await Login("reader"); };
        using (var changed = await Send(currentChat)) await Error(changed, 403);
        calls = model.GenerationCalls;
        using (var disabled = await Send(currentChat)) await Error(disabled, 404);
        Assert.Equal(calls, model.GenerationCalls);
        Assert.Equal(0, model.EmbedCalls);
        await using var final = isolated.CreateContext();
        var failed = await final.ChatMessages.SingleAsync(message => message.ChatId == currentChat && message.Role == ChatMessageRole.Assistant);
        Assert.Equal(ChatMessageStatus.Failed, failed.Status); Assert.Empty(failed.Content);
        Assert.Empty(failed.Sources);
        Assert.Equal(5, (await final.AgentVersions.SingleAsync(version => version.Id == final.Chats.Single(chat => chat.Id == currentChat).AgentVersionId)).Number);
    }
    private static async Task Error(HttpResponseMessage response, int status)
    {
        Assert.Equal(status, (int)response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("PRIVATE_INSTRUCTIONS", text); Assert.DoesNotContain("MODEL_PRIVATE_RESPONSE", text);
        using var json = JsonDocument.Parse(text);
        Assert.Equal(response.Headers.GetValues("X-Request-ID").Single(), json.RootElement.GetProperty("requestId").GetString());
    }
    private static AppUser User(string name, string role)
    {
        var user = new AppUser { Username = name, NormalizedUsername = name.ToUpperInvariant(), Role = role };
        user.PasswordHash = new UserPasswordHasher().Hash(user, "agent-application-test-password"); return user;
    }
}
