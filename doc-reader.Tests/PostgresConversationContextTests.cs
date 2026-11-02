using System.Net;
using System.Text.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.Models;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.AI;
using doc_reader.Infrastructure.Authentication;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Documents;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;
using Host = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresConversationContextTests
{
    [PostgreSqlFact] public Task OrdinaryContextSkipsFailedPendingAndRevokedPairs() => VerifyAsync(false);
    [PostgreSqlFact] public Task AgentContextSkipsFailedPendingAndRevokedPairs() => VerifyAsync(true);

    private static async Task VerifyAsync(bool agent)
    {
        await using var isolated = await Database.CreateAsync();
        var actor = User("reader", "user"); var publisher = User("publisher", "admin");
        var denied = new Document { OwnerId = publisher.Id, RelativePath = "revoked.txt", ContentHash = new string('a', 64) };
        var chat = new Chat { UserId = actor.Id, Title = "history", CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow };
        await using (var db = isolated.CreateContext())
        {
            await db.Database.MigrateAsync(); db.Users.AddRange(actor, publisher); db.Documents.Add(denied); await db.SaveChangesAsync();
            if (agent)
            {
                var version = await new AgentConfigurationService(new EfAgentConfigurationStore(db)).SaveAsync(publisher.Id, null,
                    PostgresAgentConfigurationTests.Request([actor.Id], [], []) with
                    { Model = new("local", 4096, null, 512) }, "context-config", default);
                chat.AgentId = version.AgentId; chat.AgentVersionId = version.Id;
            }
            db.Chats.Add(chat);
            ChatMessage Row(ChatMessageRole role, ChatMessageStatus status, string text, bool source = false) => new()
            {
                ChatId = chat.Id,
                Role = role,
                Status = status,
                Content = text,
                DocumentAccessTracked = true,
                CreatedAtUtc = DateTime.UtcNow,
                DocumentReferences = source ? [new() { DocumentId = denied.Id }] : []
            };
            db.ChatMessages.AddRange(Row(ChatMessageRole.User, ChatMessageStatus.Completed, "successful question"),
                Row(ChatMessageRole.Assistant, ChatMessageStatus.Completed, "successful answer"),
                Row(ChatMessageRole.User, ChatMessageStatus.Completed, "failed question"), Row(ChatMessageRole.Assistant, ChatMessageStatus.Failed, "failed prefix"),
                Row(ChatMessageRole.User, ChatMessageStatus.Completed, "revoked question", true), Row(ChatMessageRole.Assistant, ChatMessageStatus.Completed, "revoked answer", true),
                Row(ChatMessageRole.User, ChatMessageStatus.Completed, "pending question"), Row(ChatMessageRole.Assistant, ChatMessageStatus.Pending, "pending prefix"));
            await db.SaveChangesAsync();
        }
        using var model = new ConversationContextTests.Model();
        var pipeline = new RagPipeline(BackendOptions.Read(new ConfigurationBuilder().Build(), Path.GetTempPath()), model);
        await using var host = await Host.StartAsync(configureServices: services =>
        {
            services.AddScoped(_ => isolated.CreateContext()); services.AddScoped<IAccountStore, EfAccountStore>(); services.AddScoped<IChatStore, EfChatStore>();
            services.AddScoped<IAgentMessageStore, EfAgentMessageStore>(); services.AddScoped<IDocumentCatalogStore, EfDocumentCatalogStore>();
            services.AddScoped<IDocumentLibrary, FileDocumentLibrary>();
            services.AddSingleton<IAnswerGenerator>(pipeline); services.AddSingleton<IAgentAnswerGenerator>(pipeline);
        });
        using var login = await host.SendAsync(HttpMethod.Post, "/api/auth/login", """{"username":"reader","password":"CONTEXT_TEST_PASSWORD"}""");
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        using var response = await host.SendAsync(HttpMethod.Post, $"/api/{(agent ? "agent-chats" : "chats")}/{chat.Id}/messages", """{"prompt":"current question","useDocuments":false}""");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(model.Generation!);
        var turns = body.RootElement.GetProperty("messages").Deserialize<ConversationTurn[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal(new[] { "successful question", "successful answer", "current question" }, turns.Skip(1).Select(turn => turn.Content));
        Assert.True(ConversationContextBuilder.Estimate(turns) + 512 + 256 <= 4096);
        await using var check = isolated.CreateContext();
        Assert.Equal(10, await check.ChatMessages.CountAsync());
        var latest = await check.ChatMessages.Include(message => message.DocumentReferences).OrderByDescending(message => message.Id).FirstAsync();
        Assert.Equal(ChatMessageStatus.Completed, latest.Status); Assert.Empty(latest.DocumentReferences);
    }

    private static AppUser User(string name, string role)
    {
        var user = new AppUser { Username = name, NormalizedUsername = name.ToUpperInvariant(), Role = role };
        user.PasswordHash = new UserPasswordHasher().Hash(user, "CONTEXT_TEST_PASSWORD"); return user;
    }
}
