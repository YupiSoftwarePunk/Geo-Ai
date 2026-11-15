using doc_reader.Infrastructure.Persistence;
using doc_reader.Application.Contracts;
using doc_reader.Application.Options;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresChatOperationLockTests
{
    [PostgreSqlFact]
    public async Task LostSessionCannotPublishAfterAnotherServiceRenamesChat()
    {
        await using var isolated = await Database.CreateAsync();
        var user = new AppUser { Username = "lost-chat-lock", NormalizedUsername = "LOST-CHAT-LOCK", PasswordHash = "test-only" };
        var chat = new Chat { UserId = user.Id, Title = "before", CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow };
        await using (var setup = isolated.CreateContext())
        {
            await setup.Database.MigrateAsync(); setup.Users.Add(user); setup.Chats.Add(chat); await setup.SaveChangesAsync();
        }
        await using var first = isolated.CreateContext();
        await using var second = isolated.CreateContext();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var generator = new ApplicationServicesTests.FakeGenerator
        {
            OnStream = async (_, token) => { entered.TrySetResult(); await release.Task.WaitAsync(token); }
        };
        ChatService Service(ChatDbContext db) => new(new EfChatStore(db), generator, new(12), PaginationOptions.Default,
            NullLogger<ChatService>.Instance, new CurrentUser(user.Id), new ApplicationServicesTests.FakeDocuments(),
            new AllowGenerationAccess(), new ImmediateInferenceExecutor(), chatLock: new PostgresChatOperationLock(db), inputLimits: TestPromptLimits.Default);
        var sending = Service(first).SendMessageAsync(chat.Id, "question", false, null, default, (_, _) => Task.CompletedTask);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            var processId = ((NpgsqlConnection)first.Database.GetDbConnection()).ProcessID;
            await second.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_terminate_backend({processId})");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            Assert.NotNull(await Service(second).RenameAsync(chat.Id, "after", timeout.Token));
        }
        finally { release.TrySetResult(); }
        await Assert.ThrowsAnyAsync<Exception>(() => sending);
        await using var check = isolated.CreateContext();
        Assert.Equal("after", (await check.Chats.AsNoTracking().SingleAsync(item => item.Id == chat.Id)).Title);
        Assert.DoesNotContain(await check.ChatMessages.AsNoTracking().Where(item => item.ChatId == chat.Id).ToListAsync(),
            message => message.Role == ChatMessageRole.Assistant && message.Status == ChatMessageStatus.Completed);
    }

    [PostgreSqlFact]
    public async Task SeparateChatServicesSerializeSendAndDelete()
    {
        await using var isolated = await Database.CreateAsync();
        var user = new AppUser { Username = "chat-lock", NormalizedUsername = "CHAT-LOCK", PasswordHash = "test-only" };
        var chat = new Chat { UserId = user.Id, Title = "chat", CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow };
        await using (var setup = isolated.CreateContext())
        {
            await setup.Database.MigrateAsync();
            setup.Users.Add(user); setup.Chats.Add(chat); await setup.SaveChangesAsync();
        }
        await using var first = isolated.CreateContext();
        await using var second = isolated.CreateContext();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var generator = new ApplicationServicesTests.FakeGenerator
        {
            OnStream = async (_, token) => { entered.TrySetResult(); await release.Task.WaitAsync(token); }
        };
        ChatService Service(ChatDbContext db) => new(new EfChatStore(db), generator, new(12), PaginationOptions.Default,
            NullLogger<ChatService>.Instance, new CurrentUser(user.Id), new ApplicationServicesTests.FakeDocuments(),
            new AllowGenerationAccess(), new ImmediateInferenceExecutor(), chatLock: new PostgresChatOperationLock(db), inputLimits: TestPromptLimits.Default);
        var sender = Service(first); var deleter = Service(second);
        var sending = sender.SendMessageAsync(chat.Id, "question", false, null, default, (_, _) => Task.CompletedTask);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var deleting = deleter.DeleteAsync(chat.Id, default);
        try { Assert.False(deleting.IsCompleted); }
        finally { release.TrySetResult(); }
        Assert.NotNull(await sending);
        Assert.True(await deleting.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [PostgreSqlFact]
    public async Task SeparateContextsSerializeTheSameChatButNotOtherChats()
    {
        await using var isolated = await Database.CreateAsync();
        await using var first = isolated.CreateContext();
        await using var second = isolated.CreateContext();
        await using var third = isolated.CreateContext();
        var chat = Guid.NewGuid();
        var owner = new PostgresChatOperationLock(first);
        var waiter = new PostgresChatOperationLock(second);
        var independent = new PostgresChatOperationLock(third);
        var otherChat = Guid.NewGuid();
        using var held = await owner.AcquireAsync(chat, default);
        var pending = waiter.AcquireAsync(chat, default).AsTask();
        Assert.False(pending.IsCompleted);
        using (await independent.AcquireAsync(otherChat, default))
            await independent.ValidateAsync(otherChat, default);
        held.Dispose();
        using var acquired = await pending.WaitAsync(TimeSpan.FromSeconds(10));
        await waiter.ValidateAsync(chat, default);
    }

    [PostgreSqlFact]
    public async Task CancelledWaiterDoesNotReleaseTheExistingLease()
    {
        await using var isolated = await Database.CreateAsync();
        await using var first = isolated.CreateContext();
        await using var second = isolated.CreateContext();
        var chat = Guid.NewGuid();
        var owner = new PostgresChatOperationLock(first);
        var waiter = new PostgresChatOperationLock(second);
        using var held = await owner.AcquireAsync(chat, default);
        using var cancellation = new CancellationTokenSource();
        var pending = waiter.AcquireAsync(chat, cancellation.Token).AsTask();
        Assert.False(pending.IsCompleted);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        await owner.ValidateAsync(chat, default);
    }

    [PostgreSqlFact]
    public async Task TerminatedSessionFailsValidationAndReleasesTheLock()
    {
        await using var isolated = await Database.CreateAsync();
        await using var first = isolated.CreateContext();
        await using var second = isolated.CreateContext();
        var chat = Guid.NewGuid();
        var owner = new PostgresChatOperationLock(first);
        using var held = await owner.AcquireAsync(chat, default);
        var processId = ((NpgsqlConnection)first.Database.GetDbConnection()).ProcessID;
        await second.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_terminate_backend({processId})");
        await Assert.ThrowsAnyAsync<Exception>(() => owner.ValidateAsync(chat, default));
        // Even if EF opens another physical session, it must not execute commands
        // under the lease that belonged to the terminated PostgreSQL session.
        await first.Database.CloseConnectionAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => first.Database.ExecuteSqlRawAsync("SELECT 1"));
        held.Dispose();
        var replacement = new PostgresChatOperationLock(second);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var acquired = await replacement.AcquireAsync(chat, timeout.Token);
        await replacement.ValidateAsync(chat, default);
    }

    private sealed class CurrentUser(Guid id) : ICurrentUser
    {
        public Guid UserId => id;
        public Guid SessionId { get; } = Guid.NewGuid();
    }
}
