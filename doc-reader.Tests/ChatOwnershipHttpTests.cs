using System.Net;
using System.Net.Http.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Chats;
using doc_reader.Application.DTO.Errors;
using doc_reader.Application.Exceptions;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Authentication;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using TestHost = doc_reader.Tests.ApiErrorHttpTests.TestHost;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;

namespace doc_reader.Tests;

public sealed class ChatOwnershipHttpTests
{
    [Theory]
    [InlineData("user")]
    [InlineData("department_head")]
    [InlineData("knowledge_admin")]
    [InlineData("admin")]
    [InlineData("auditor")]
    public async Task RealHttpRoutesEnforceOwnershipAndRoleAcrossListsCursorsAndWrites(string role)
    {
        await using var host = await TestHost.StartAsync(failGeneration: false);
        var data = new Scenario(host.State.UserId, role);
        host.State.Users.Add(data.OtherUser);
        host.State.Chats.AddRange(data.Chats);
        host.State.Messages.AddRange(data.Messages);
        await host.LoginAsync(role);
        await VerifyAsync(host, data);
        Assert.Contains(data.Foreign, host.State.Chats);
        Assert.Equal("PRIVATE_OTHER_MESSAGE", Assert.Single(host.State.Messages, message => message.ChatId == data.Foreign.Id).Content);
    }

    internal static async Task VerifyAsync(TestHost host, Scenario data)
    {
        var allowed = data.Role != "auditor";
        var missing = Guid.NewGuid();
        foreach (var id in new[] { data.Foreign.Id, missing })
        {
            foreach (var path in new[] { $"/api/chats/{id}", $"/api/chats/{id}/messages?beforeMessageId={Scenario.ForeignCursor}" })
                await DeniedAsync(host, HttpMethod.Get, path, allowed ? 404 : 403);
            await DeniedAsync(host, HttpMethod.Post, $"/api/chats/{id}/messages", allowed ? 404 : 403,
                """{"prompt":"must not generate","useDocuments":true}""");
            await DeniedAsync(host, HttpMethod.Delete, $"/api/chats/{id}", allowed ? 404 : 403);
            await DeniedAsync(host, HttpMethod.Patch, $"/api/chats/{id}", allowed ? 404 : 403, """{"title":"must not rename"}""");
        }

        // Both IDs are client input: mixing one's own user/chat with somebody else's must never authorize reading.
        var admin = data.Role == "admin";
        foreach (var path in new[]
        {
            $"/api/users/{data.OtherUser.Id}/chats",
            $"/api/users/{missing}/chats",
            $"/api/users/{data.OtherUser.Id}/chats/{data.Foreign.Id}/messages",
            $"/api/users/{data.OtherUser.Id}/chats/{data.First.Id}/messages",
            $"/api/users/{data.OwnerId}/chats/{data.Foreign.Id}/messages",
            $"/api/users/{data.OwnerId}/chats/{missing}/messages"
        }) await DeniedAsync(host, HttpMethod.Get, path, admin ? 404 : 403);
        Assert.Equal(0, host.Generator.Calls);

        if (!allowed)
        {
            foreach (var path in new[] { "/api/chats", $"/api/chats/{data.First.Id}", $"/api/chats/{data.First.Id}/messages" })
                await DeniedAsync(host, HttpMethod.Get, path, 403);
            await DeniedAsync(host, HttpMethod.Post, $"/api/chats/{data.First.Id}/messages", 403, """{"prompt":"hello","useDocuments":false}""");
            await DeniedAsync(host, HttpMethod.Delete, $"/api/chats/{data.Second.Id}", 403);
            return;
        }

        foreach (var prefix in admin ? new[] { "/api/chats", $"/api/users/{data.OwnerId}/chats" } : new[] { "/api/chats" })
        {
            using var firstPage = await host.SendAsync(HttpMethod.Get, prefix + "?limit=1");
            Assert.Equal(HttpStatusCode.OK, firstPage.StatusCode);
            Assert.Equal(data.First.Id, Assert.Single((await firstPage.Content.ReadFromJsonAsync<ChatSummaryResponse[]>())!).Id);
            Assert.Equal("true", firstPage.Headers.GetValues("X-Has-More").Single());
            Assert.Equal("1", firstPage.Headers.GetValues("X-Next-Offset").Single());
            using var next = await host.SendAsync(HttpMethod.Get, prefix + "?limit=1&offset=1");
            Assert.Equal(data.Second.Id, Assert.Single((await next.Content.ReadFromJsonAsync<ChatSummaryResponse[]>())!).Id);
            Assert.Equal("false", next.Headers.GetValues("X-Has-More").Single());
        }

        foreach (var prefix in admin ? new[] { $"/api/chats/{data.First.Id}/messages", $"/api/users/{data.OwnerId}/chats/{data.First.Id}/messages" }
                     : new[] { $"/api/chats/{data.First.Id}/messages" })
        {
            using var page = await host.SendAsync(HttpMethod.Get, prefix + "?limit=1");
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            Assert.Equal(Scenario.LastOwnId, Assert.Single((await page.Content.ReadFromJsonAsync<ChatMessageResponse[]>())!).Id);
            var cursor = page.Headers.GetValues("X-Next-Cursor").Single();
            Assert.Equal(Scenario.LastOwnId.ToString(System.Globalization.CultureInfo.InvariantCulture), cursor);
            foreach (var boundary in new[] { cursor, Scenario.ForeignCursor })
            {
                using var previous = await host.SendAsync(HttpMethod.Get, prefix + "?beforeMessageId=" + boundary);
                Assert.Equal(HttpStatusCode.OK, previous.StatusCode);
                var message = Assert.Single((await previous.Content.ReadFromJsonAsync<ChatMessageResponse[]>())!);
                Assert.Equal(Scenario.FirstOwnId, message.Id);
                Assert.Equal("OWN_FIRST", message.Content);
            }
        }
        using var detail = await host.SendAsync(HttpMethod.Get, $"/api/chats/{data.First.Id}");
        Assert.Equal(data.First.Id, (await detail.Content.ReadFromJsonAsync<ChatDetailResponse>())!.Id);
        using var sent = await host.SendAsync(HttpMethod.Post, $"/api/chats/{data.First.Id}/messages", """{"prompt":"hello","useDocuments":false}""");
        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        Assert.Equal(1, host.Generator.Calls);
        Assert.DoesNotContain(host.Generator.History, turn => turn.Content.Contains("PRIVATE_OTHER", StringComparison.Ordinal));
        using var deleted = await host.SendAsync(HttpMethod.Delete, $"/api/chats/{data.Second.Id}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        await DeniedAsync(host, HttpMethod.Get, $"/api/chats/{data.Second.Id}", 404);
    }

    private static async Task DeniedAsync(TestHost host, HttpMethod method, string path, int status, string? body = null)
    {
        using var response = await host.SendAsync(method, path, body);
        Assert.Equal(status, (int)response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("PRIVATE_OTHER", text);
        var error = (await response.Content.ReadFromJsonAsync<ApiErrorResponse>())!;
        Assert.Equal(status == 403 ? "access_denied" : path.EndsWith("/chats", StringComparison.Ordinal) ? "user_not_found" : "chat_not_found", error.Code);
        Assert.Equal(host.RequestId, error.RequestId);
        Assert.False(response.Headers.Contains("X-Next-Cursor"));
        Assert.False(response.Headers.Contains("X-Next-Offset"));
    }

    internal sealed class Scenario
    {
        internal const long FirstOwnId = 9007199254740993;
        internal const string ForeignCursor = "9007199254740994";
        internal const long LastOwnId = 9007199254740995;
        internal Guid OwnerId { get; }
        internal string Role { get; }
        internal AppUser OtherUser { get; } = new() { Username = "other", NormalizedUsername = "OTHER", PasswordHash = "TEST_HASH", Role = "user" };
        internal Chat First { get; }
        internal Chat Second { get; }
        internal Chat Foreign { get; }
        internal Chat[] Chats => [First, Foreign, Second];
        internal ChatMessage[] Messages { get; }
        internal Scenario(Guid ownerId, string role)
        {
            OwnerId = ownerId;
            Role = role;
            var now = DateTime.UtcNow;
            First = new() { UserId = ownerId, Title = "OWN_NEWER", CreatedAtUtc = now, UpdatedAtUtc = now.AddMinutes(2) };
            Second = new() { UserId = ownerId, Title = "OWN_OLDER", CreatedAtUtc = now, UpdatedAtUtc = now };
            Foreign = new() { UserId = OtherUser.Id, Title = "PRIVATE_OTHER_TITLE", CreatedAtUtc = now, UpdatedAtUtc = now.AddMinutes(1) };
            Messages = [Message(FirstOwnId, First.Id, "OWN_FIRST"), Message(long.Parse(ForeignCursor), Foreign.Id, "PRIVATE_OTHER_MESSAGE"), Message(LastOwnId, First.Id, "OWN_LAST")];
        }
        private static ChatMessage Message(long id, Guid chatId, string content) => new()
        {
            Id = id,
            ChatId = chatId,
            Content = content,
            Role = ChatMessageRole.User,
            Status = ChatMessageStatus.Completed,
            CreatedAtUtc = DateTime.UtcNow,
            DocumentAccessTracked = true
        };
    }
}

[Trait("Category", "PostgreSQL")]
public sealed class PostgresChatOwnershipTests
{
    [PostgreSqlFact]
    public Task UserOwnsOnlyTheirChats() => VerifyAsync("user");
    [PostgreSqlFact]
    public Task HeadOwnsOnlyTheirChats() => VerifyAsync("department_head");
    [PostgreSqlFact]
    public Task KnowledgeAdminOwnsOnlyTheirChats() => VerifyAsync("knowledge_admin");
    [PostgreSqlFact]
    public Task AdminDoesNotOwnOtherAccountsChats() => VerifyAsync("admin");
    [PostgreSqlFact]
    public Task AuditorCannotReadOrModifyChats() => VerifyAsync("auditor");

    private static async Task VerifyAsync(string role)
    {
        await using var isolated = await Database.CreateAsync();
        var actor = new AppUser { Username = "reader", NormalizedUsername = "READER", Role = role };
        actor.PasswordHash = new UserPasswordHasher().Hash(actor, "OWNERSHIP_TEST_PASSWORD");
        var data = new ChatOwnershipHttpTests.Scenario(actor.Id, role);
        await using (var database = isolated.CreateContext())
        {
            await database.Database.MigrateAsync();
            database.Users.AddRange(actor, data.OtherUser);
            database.Chats.AddRange(data.Chats);
            database.ChatMessages.AddRange(data.Messages);
            await database.SaveChangesAsync();
            var store = new EfChatStore(database);
            Assert.False(await store.HasUserMessagesAsync(actor.Id, data.Foreign.Id, default));
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => store.GetHistoryAsync(actor.Id, data.Foreign.Id, 0, 12, default));
            Assert.True(await store.HasUserMessagesAsync(actor.Id, data.First.Id, default));
            Assert.Equal(2, (await store.GetHistoryAsync(actor.Id, data.First.Id, 0, 12, default)).Count);
        }
        await using var host = await TestHost.StartAsync(failGeneration: false, configureServices: services =>
        {
            services.AddScoped(_ => isolated.CreateContext());
            services.AddScoped<IChatStore, EfChatStore>();
            services.AddScoped<IAccountStore, EfAccountStore>();
        });
        using var login = await host.SendAsync(HttpMethod.Post, "/api/auth/login", """{"username":"reader","password":"OWNERSHIP_TEST_PASSWORD"}""");
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        await ChatOwnershipHttpTests.VerifyAsync(host, data);
        await using var check = isolated.CreateContext();
        Assert.Equal("PRIVATE_OTHER_TITLE", (await check.Chats.AsNoTracking().SingleAsync(chat => chat.Id == data.Foreign.Id)).Title);
        Assert.Equal("PRIVATE_OTHER_MESSAGE", (await check.ChatMessages.AsNoTracking().SingleAsync(message => message.ChatId == data.Foreign.Id)).Content);
        Assert.Equal(role == "auditor" ? 3 : 2, await check.Chats.CountAsync());
        Assert.Equal(role == "auditor" ? 3 : 5, await check.ChatMessages.CountAsync());
    }
}
