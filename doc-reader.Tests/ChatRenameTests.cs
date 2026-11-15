using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Chats;
using doc_reader.Application.Options;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Authentication;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Host = doc_reader.Tests.ApiErrorHttpTests.TestHost;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;

namespace doc_reader.Tests;

public sealed class ChatRenameTests
{
    [Theory]
    [InlineData("user")]
    [InlineData("department_head")]
    [InlineData("knowledge_admin")]
    [InlineData("admin")]
    public async Task OwnerRenamesOnlyMetadataAndSeesNameInDetailAndList(string role)
    {
        await using var host = await Host.StartAsync(failGeneration: false);
        await host.LoginAsync(role);
        var chat = await host.CreateChatAsync();
        var row = host.State.Chats.Single();
        var created = row.CreatedAtUtc;
        host.State.Messages.Add(new() { Id = 9007199254740993, ChatId = chat.Id, Content = "PRIVATE_HISTORY", Status = ChatMessageStatus.Completed, Role = ChatMessageRole.User });
        using var response = await host.SendAsync(HttpMethod.Patch, $"/api/chats/{chat.Id}",
            """{"title":"  Новый\n диалог  ","userId":"11111111-1111-1111-1111-111111111111","agentId":"22222222-2222-2222-2222-222222222222"}""");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var renamed = (await response.Content.ReadFromJsonAsync<ChatDetailResponse>())!;
        Assert.Equal("Новый диалог", renamed.Title);
        Assert.Equal(chat.Id, renamed.Id);
        Assert.Equal(created, renamed.CreatedAtUtc);
        Assert.True(renamed.UpdatedAtUtc >= chat.UpdatedAtUtc);
        Assert.Equal(host.State.UserId, row.UserId);
        Assert.Null(row.AgentId);
        Assert.Equal("PRIVATE_HISTORY", Assert.Single(host.State.Messages).Content);
        Assert.Equal(9007199254740993, host.State.Messages[0].Id);
        Assert.DoesNotContain("PRIVATE_HISTORY", await response.Content.ReadAsStringAsync());
        using var detail = await host.SendAsync(HttpMethod.Get, $"/api/chats/{chat.Id}");
        Assert.Equal("Новый диалог", (await detail.Content.ReadFromJsonAsync<ChatDetailResponse>())!.Title);
        using var list = await host.SendAsync(HttpMethod.Get, "/api/chats");
        Assert.Equal("Новый диалог", Assert.Single((await list.Content.ReadFromJsonAsync<ChatSummaryResponse[]>())!).Title);
        Assert.Equal(host.RequestId, response.Headers.GetValues("X-Request-ID").Single());
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"title\":null}")]
    [InlineData("{\"title\":\"\"}")]
    [InlineData("{\"title\":\" \\t\\n \"}")]
    public async Task InvalidTitleIsRejectedWithoutChangingChat(string body)
    {
        await using var host = await Host.StartAsync();
        await host.LoginAsync("user");
        var chat = await host.CreateChatAsync();
        using var response = await host.SendAsync(HttpMethod.Patch, $"/api/chats/{chat.Id}", body);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var error = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("validation_failed", error.RootElement.GetProperty("code").GetString());
        Assert.Equal(chat.Title, host.State.Chats.Single().Title);
    }

    [Theory]
    [InlineData(200, 200)]
    [InlineData(201, 400)]
    public async Task ExistingTitleLengthLimitIsEnforced(int length, int status)
    {
        await using var host = await Host.StartAsync();
        await host.LoginAsync("user");
        var chat = await host.CreateChatAsync();
        using var response = await host.SendAsync(HttpMethod.Patch, $"/api/chats/{chat.Id}", JsonSerializer.Serialize(new { title = new string('я', length) }));
        Assert.Equal(status, (int)response.StatusCode);
    }

    [Theory]
    [InlineData(false, "user", 401)]
    [InlineData(true, "auditor", 403)]
    public async Task AuthenticationAndRoleAreRequired(bool login, string role, int status)
    {
        await using var host = await Host.StartAsync();
        if (login) await host.LoginAsync(role);
        var row = new Chat { UserId = host.State.UserId, Title = "unchanged" };
        host.State.Chats.Add(row);
        using var response = await host.SendAsync(HttpMethod.Patch, $"/api/chats/{row.Id}", """{"title":"new"}""");
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal("unchanged", row.Title);
    }

    [Fact]
    public async Task MissingCsrfAndBoundAgentIdCannotRenameOrdinaryChat()
    {
        await using var host = await Host.StartAsync();
        await host.LoginAsync("user");
        var chat = await host.CreateChatAsync();
        using var csrf = await host.SendAsync(HttpMethod.Patch, $"/api/chats/{chat.Id}", """{"title":"new"}""", csrf: false);
        Assert.Equal(HttpStatusCode.BadRequest, csrf.StatusCode);
        var bound = new Chat { UserId = host.State.UserId, AgentId = Guid.NewGuid(), AgentVersionId = Guid.NewGuid(), Title = "bound" };
        host.State.Chats.Add(bound);
        using var response = await host.SendAsync(HttpMethod.Patch, $"/api/chats/{bound.Id}", """{"title":"new"}""");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("bound", bound.Title);
    }

    [Fact]
    public async Task ExplicitRenameToDefaultTextSurvivesFirstMessage()
    {
        await using var host = await Host.StartAsync(failGeneration: false);
        await host.LoginAsync("user");
        var chat = await host.CreateChatAsync();
        using var rename = await host.SendAsync(HttpMethod.Patch, $"/api/chats/{chat.Id}", """{"title":"New chat"}""");
        Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
        using var message = await host.SendAsync(HttpMethod.Post, $"/api/chats/{chat.Id}/messages", """{"prompt":"should not replace explicit title","useDocuments":false}""");
        Assert.Equal(HttpStatusCode.OK, message.StatusCode);
        Assert.Equal("New chat", host.State.Chats.Single().Title);
    }

    [Fact]
    public async Task RenameWaitsForCurrentSendAndCanceledWaitDoesNotMutateTitle()
    {
        var state = new ApplicationServicesTests.State();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var generator = new ApplicationServicesTests.FakeGenerator { OnStream = async (_, token) => { entered.TrySetResult(); await release.Task.WaitAsync(token); } };
        var service = new ChatService(state, generator, new(12), PaginationOptions.Default, NullLogger<ChatService>.Instance,
            state, new ApplicationServicesTests.FakeDocuments(), new AllowGenerationAccess(), new ImmediateInferenceExecutor(), inputLimits: TestPromptLimits.Default);
        var chat = await service.CreateAsync("original", default);
        var sending = service.SendMessageAsync(chat.Id, "hello", false, null, default, (_, _) => Task.CompletedTask);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using var cancel = new CancellationTokenSource();
        var renaming = service.RenameAsync(chat.Id, "must not write", cancel.Token);
        Assert.False(renaming.IsCompleted);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => renaming);
        Assert.Equal("original", state.Chats.Single().Title);
        release.TrySetResult();
        await sending;
        Assert.Equal("final", (await service.RenameAsync(chat.Id, "final", default))!.Title);
    }

    [Fact]
    public async Task AccessRevokedWhileWaitingPreventsRename()
    {
        var state = new ApplicationServicesTests.State();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var access = new RevocableAccess();
        var generator = new ApplicationServicesTests.FakeGenerator { OnStream = async (_, token) => { entered.TrySetResult(); await release.Task.WaitAsync(token); } };
        var service = new ChatService(state, generator, new(12), PaginationOptions.Default, NullLogger<ChatService>.Instance,
            state, new ApplicationServicesTests.FakeDocuments(), access, new ImmediateInferenceExecutor(), inputLimits: TestPromptLimits.Default);
        var chat = await service.CreateAsync("original", default);
        var sending = service.SendMessageAsync(chat.Id, "hello", false, null, default, (_, _) => Task.CompletedTask);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var renaming = service.RenameAsync(chat.Id, "forbidden", default);
        access.Allowed = false;
        release.TrySetResult();
        await Assert.ThrowsAsync<doc_reader.Application.Exceptions.ResourceAccessDeniedException>(() => sending);
        await Assert.ThrowsAsync<doc_reader.Application.Exceptions.ResourceAccessDeniedException>(() => renaming);
        Assert.Equal("original", state.Chats.Single().Title);
    }

    private sealed class RevocableAccess : IGenerationAccessValidator
    {
        internal bool Allowed = true;
        public Task ValidateAsync(Guid userId, Guid sessionId, Guid? chatId, CancellationToken token) => Allowed ? Task.CompletedTask : throw new doc_reader.Application.Exceptions.ResourceAccessDeniedException();
        public Task ValidateAgentAsync(Guid userId, Guid sessionId, Guid chatId, Guid versionId, CancellationToken token) => ValidateAsync(userId, sessionId, chatId, token);
    }
}

[Trait("Category", "PostgreSQL")]
public sealed class PostgresChatRenameTests
{
    [PostgreSqlFact]
    public async Task RealHttpRenamePersistsWithoutTouchingHistoryAndForeignRows()
    {
        await using var isolated = await Database.CreateAsync();
        var actor = new AppUser { Username = "reader", NormalizedUsername = "READER", Role = "user" };
        actor.PasswordHash = new UserPasswordHasher().Hash(actor, "RENAME_TEST_PASSWORD");
        var other = new AppUser { Username = "other", NormalizedUsername = "OTHER", Role = "user", PasswordHash = "TEST_HASH" };
        var created = DateTime.UtcNow.AddDays(-1);
        var own = new Chat { UserId = actor.Id, Title = "old", CreatedAtUtc = created, UpdatedAtUtc = created };
        var foreign = new Chat { UserId = other.Id, Title = "private", CreatedAtUtc = created, UpdatedAtUtc = created };
        await using (var db = isolated.CreateContext())
        {
            await db.Database.MigrateAsync();
            db.Users.AddRange(actor, other); db.Chats.AddRange(own, foreign);
            db.ChatMessages.Add(new() { Id = 9007199254740993, ChatId = own.Id, Role = ChatMessageRole.User, Content = "KEEP_HISTORY", Status = ChatMessageStatus.Completed, CreatedAtUtc = created, DocumentAccessTracked = true });
            await db.SaveChangesAsync();
        }
        await using var host = await Host.StartAsync(configureServices: services =>
        {
            services.AddScoped(_ => isolated.CreateContext());
            services.AddScoped<IChatStore, EfChatStore>(); services.AddScoped<IAccountStore, EfAccountStore>();
        });
        using var login = await host.SendAsync(HttpMethod.Post, "/api/auth/login", """{"username":"reader","password":"RENAME_TEST_PASSWORD"}""");
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        using var rename = await host.SendAsync(HttpMethod.Patch, $"/api/chats/{own.Id}", """{"title":"  После перезапуска  "}""");
        Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
        using var denied = await host.SendAsync(HttpMethod.Patch, $"/api/chats/{foreign.Id}", """{"title":"forbidden"}""");
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        await using var check = isolated.CreateContext();
        var row = await check.Chats.AsNoTracking().SingleAsync(chat => chat.Id == own.Id);
        Assert.Equal("После перезапуска", row.Title); Assert.Equal(actor.Id, row.UserId);
        Assert.Equal((await rename.Content.ReadFromJsonAsync<ChatDetailResponse>())!.CreatedAtUtc, row.CreatedAtUtc);
        Assert.Equal("private", (await check.Chats.AsNoTracking().SingleAsync(chat => chat.Id == foreign.Id)).Title);
        var message = await check.ChatMessages.SingleAsync();
        Assert.Equal(9007199254740993, message.Id); Assert.Equal("KEEP_HISTORY", message.Content);
    }
}
