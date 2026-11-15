using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Chats;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Authentication;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Documents;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;
using Host = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresMessageRequestTests
{
    private const string Previous = "20261029094345_DepartmentsAndResourceBoundaries";
    private const string Body = """{"prompt":"question","useDocuments":true}""";
    [PostgreSqlFact] public Task OrdinaryReplaySurvivesRestartButNeverRevocationOrDeletion() => VerifyAsync(false);
    [PostgreSqlFact] public Task AgentReplaySurvivesRestartButNeverRevocationOrDeletion() => VerifyAsync(true);

    [PostgreSqlFact]
    public async Task RecoveryWorkerSkipsLiveLeaseAndRecoversWithoutInference()
    {
        await using var isolated = await Database.CreateAsync();
        var user = User("worker-recovery", "user");
        var chat = new Chat { UserId = user.Id, CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow };
        var unfinished = new ChatMessage { ChatId = chat.Id, Role = ChatMessageRole.Assistant, Status = ChatMessageStatus.Pending, Content = "partial", CreatedAtUtc = DateTime.UtcNow };
        var completed = new ChatMessage { ChatId = chat.Id, Role = ChatMessageRole.Assistant, Status = ChatMessageStatus.Completed, Content = "durable answer", CreatedAtUtc = DateTime.UtcNow };
        var liveKey = Guid.NewGuid(); var completeKey = Guid.NewGuid();
        await using (var db = isolated.CreateContext())
        {
            await db.Database.MigrateAsync(); db.Users.Add(user); db.Chats.Add(chat); db.ChatMessages.AddRange(unfinished, completed);
            await db.SaveChangesAsync();
            db.Set<ChatMessageRequest>().AddRange(
                new() { ChatId = chat.Id, Key = liveKey, BodyHash = new string('a', 64), CreatedAtUtc = DateTime.UtcNow, Status = MessageRequestStatus.Pending, AssistantMessageId = unfinished.Id },
                new() { ChatId = chat.Id, Key = completeKey, BodyHash = new string('b', 64), CreatedAtUtc = DateTime.UtcNow, Status = MessageRequestStatus.Pending, AssistantMessageId = completed.Id });
            await db.SaveChangesAsync();
        }
        var services = new ServiceCollection();
        services.AddScoped(_ => isolated.CreateContext());
        services.AddScoped<IMessageRequestStore, EfMessageRequestStore>();
        await using var provider = services.BuildServiceProvider();
        var options = BackendOptions.Read(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(), Path.GetTempPath());
        using var worker = new doc_reader.Infrastructure.Hosting.MessageRequestRecoveryWorker(provider.GetRequiredService<IServiceScopeFactory>(), options,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<doc_reader.Infrastructure.Hosting.MessageRequestRecoveryWorker>.Instance);
        await using (var holder = isolated.CreateContext())
        {
            var active = new EfMessageRequestStore(holder);
            await using var lease = await active.TryAcquireAsync(chat.Id, liveKey, default);
            Assert.NotNull(lease);
            await worker.RecoverBatchAsync(default);
            await using var check = isolated.CreateContext();
            Assert.Equal(MessageRequestStatus.Pending, (await check.Set<ChatMessageRequest>().SingleAsync(row => row.Key == liveKey)).Status);
            Assert.Equal(MessageRequestStatus.Completed, (await check.Set<ChatMessageRequest>().SingleAsync(row => row.Key == completeKey)).Status);
        }
        await worker.RecoverBatchAsync(default); // complete the scan and reset its cursor
        await worker.RecoverBatchAsync(default);
        await using var final = isolated.CreateContext();
        var interrupted = await final.Set<ChatMessageRequest>().SingleAsync(row => row.Key == liveKey);
        Assert.Equal(MessageRequestStatus.Failed, interrupted.Status);
        Assert.Equal(MessageRequestFailure.Interrupted, interrupted.Failure);
        Assert.Equal("", (await final.ChatMessages.SingleAsync(row => row.Id == unfinished.Id)).Content);
        Assert.Equal("durable answer", (await final.ChatMessages.SingleAsync(row => row.Id == completed.Id)).Content);
    }

    private static async Task VerifyAsync(bool agent)
    {
        await using var isolated = await Database.CreateAsync();
        var reader = User("reader", "user"); var admin = User("publisher", "admin");
        const string contents = "source text";
        var document = new Document { OwnerId = admin.Id, RelativePath = "source.txt", ContentHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(contents))) };
        var legacy = new Chat { UserId = reader.Id, Title = "keep legacy", CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow };
        var chat = new Chat { UserId = reader.Id, Title = "keyed", CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow };
        await using (var db = isolated.CreateContext())
        {
            await db.GetService<IMigrator>().MigrateAsync(Previous);
            db.Users.AddRange(reader, admin); db.Chats.Add(legacy);
            document.Users.Add(new() { DocumentId = document.Id, UserId = reader.Id });
            var legacyMessage = new ChatMessage
            {
                Id = 9007199254740993,
                ChatId = legacy.Id,
                Role = ChatMessageRole.Assistant,
                Status = ChatMessageStatus.Completed,
                DocumentAccessTracked = true,
                Content = "legacy content",
                CreatedAtUtc = DateTime.UtcNow
            };
            await db.SaveChangesAsync();
            await LegacyDocuments.InsertAsync(db, document);
            await LegacyChatMessages.InsertAsync(db, [legacyMessage]);
            if (agent)
            {
                var source = await new KnowledgeSourceService(new EfKnowledgeSourceStore(db)).SaveAsync(admin.Id, null, "key-source", "", true, [], [], "key-source", default);
                db.DocumentKnowledgeSources.Add(new() { DocumentId = document.Id, KnowledgeSourceId = source.Id }); await db.SaveChangesAsync();
                var version = await new AgentConfigurationService(new EfAgentConfigurationStore(db)).SaveAsync(admin.Id, null,
                    PostgresAgentConfigurationTests.Request([reader.Id, admin.Id], [], [source.Id]), "key-config", default);
                chat.AgentId = version.AgentId; chat.AgentVersionId = version.Id;
            }
            db.Chats.Add(chat); await db.SaveChangesAsync();
            await db.Database.MigrateAsync(); await db.Database.MigrateAsync();
            Assert.Empty(await db.Set<ChatMessageRequest>().ToArrayAsync());
        }
        var script = new MessageRequestHttpTests.Script();
        async Task<Host> Start()
        {
            var host = await Host.StartAsync(configureServices: services =>
            {
            services.AddSingleton(TestPromptLimits.AgentModels);
                services.AddScoped(_ => isolated.CreateContext()); services.AddScoped<IAccountStore, EfAccountStore>();
                services.AddScoped<IChatStore, EfChatStore>(); services.AddScoped<IAgentChatStore, EfAgentChatStore>(); services.AddScoped<IAgentMessageStore, EfAgentMessageStore>();
                services.AddScoped<IDocumentCatalogStore, EfDocumentCatalogStore>(); services.AddScoped<IDocumentLibrary, FileDocumentLibrary>();
                services.AddSingleton<IAnswerGenerator>(script); services.AddSingleton<IAgentAnswerGenerator>(script);
            });
            await File.WriteAllTextAsync(Path.Combine(host.Services.GetRequiredService<BackendOptions>().Storage.DocumentRoot, document.RelativePath), contents);
            await Login(host, "reader"); return host;
        }
        var path = $"/api/{(agent ? "agent-chats" : "chats")}/{chat.Id}/messages";
        var key = Guid.NewGuid(); long messageId;
        await using (var host = await Start())
        {
            MessageRequestHttpTests.Key(host, key);
            using var response = await host.SendAsync(HttpMethod.Post, path, Body);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var message = (await response.Content.ReadFromJsonAsync<ChatMessageResponse>())!; messageId = message.Id;
            Assert.Equal(document.Id, Assert.Single(message.DocumentLinks).DocumentId);
        }
        Assert.Equal(1, script.Calls);
        // Model and message were persisted, but request finalization was lost before
        // restart. Keep the durable message link as it was before finalization.
        await using (var database = isolated.CreateContext())
        {
            var changed = await database.Set<ChatMessageRequest>().Where(request => request.ChatId == chat.Id && request.Key == key)
                .ExecuteUpdateAsync(update => update.SetProperty(request => request.Status, MessageRequestStatus.Pending));
            Assert.Equal(1, changed);
        }
        // Recreate the HTTP host; no request cache survives outside PostgreSQL.
        await using (var host = await Start())
        {
            MessageRequestHttpTests.Key(host, key);
            using var replay = await host.SendAsync(HttpMethod.Post, path, Body);
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            Assert.Equal(messageId, (await replay.Content.ReadFromJsonAsync<ChatMessageResponse>())!.Id);
            using var conflict = await host.SendAsync(HttpMethod.Post, path, """{"prompt":"different","useDocuments":true}""");
            await MessageRequestHttpTests.Error(conflict, 409, "idempotency_conflict");
            await using (var db = isolated.CreateContext()) await db.DocumentUserAccess.Where(access => access.DocumentId == document.Id).ExecuteDeleteAsync();
            using var revoked = await host.SendAsync(HttpMethod.Post, path, Body);
            Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);
            Assert.DoesNotContain("saved answer", await revoked.Content.ReadAsStringAsync());
            await using (var db = isolated.CreateContext()) { db.DocumentUserAccess.Add(new() { DocumentId = document.Id, UserId = reader.Id }); await db.SaveChangesAsync(); }
            await Login(host, "publisher");
            using var foreign = await host.SendAsync(HttpMethod.Post, path, Body);
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
            await Login(host, "reader");
            if (agent)
            {
                await using var db = isolated.CreateContext();
                await db.AgentVersions.Where(version => version.Id == chat.AgentVersionId).ExecuteUpdateAsync(update => update.SetProperty(version => version.Status, AgentState.Disabled));
                using var archive = await host.SendAsync(HttpMethod.Post, path, Body);
                Assert.Equal(HttpStatusCode.OK, archive.StatusCode); // Replay is a protected archival read, not a new inference.
                MessageRequestHttpTests.Key(host, Guid.NewGuid());
                using var inactive = await host.SendAsync(HttpMethod.Post, path, Body);
                await MessageRequestHttpTests.Error(inactive, 404, "not_found");
                using var inactiveRepeat = await host.SendAsync(HttpMethod.Post, path, Body);
                await MessageRequestHttpTests.Error(inactiveRepeat, 404, "not_found");
                Assert.Equal(1, script.Calls);
            }
            var pending = Guid.NewGuid();
            await using (var db = isolated.CreateContext())
            {
                var original = await db.Set<ChatMessageRequest>().SingleAsync(request => request.Key == key);
                var store = new EfMessageRequestStore(db);
                Assert.True((await store.BeginAsync(reader.Id, chat.Id, pending, original.BodyHash, agent, default))!.IsNew);
                var down = await Assert.ThrowsAsync<PostgresException>(() => db.GetService<IMigrator>().MigrateAsync(Previous));
                Assert.Equal(PostgresErrorCodes.CheckViolation, down.SqlState);
                // Empty newer migrations can already be rolled back before an older data guard stops the chain.
                // Restore the current schema before exercising the current application model again.
                await db.Database.MigrateAsync();
            }
            MessageRequestHttpTests.Key(host, pending);
            using var interrupted = await host.SendAsync(HttpMethod.Post, path, Body);
            await MessageRequestHttpTests.Error(interrupted, 409, "message_request_interrupted");
            MessageRequestHttpTests.Key(host, key);
            await using (var db = isolated.CreateContext()) await db.ChatMessages.Where(message => message.Id == messageId).ExecuteDeleteAsync();
            using var missingResult = await host.SendAsync(HttpMethod.Post, path, Body);
            await MessageRequestHttpTests.Error(missingResult, 409, "message_result_unavailable");
            Assert.Equal(1, script.Calls);
            var chatPath = $"/api/{(agent ? "agent-chats" : "chats")}/{chat.Id}";
            using var deleted = await host.SendAsync(HttpMethod.Delete, chatPath); Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
            using var gone = await host.SendAsync(HttpMethod.Post, path, Body); Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        }
        await using var check = isolated.CreateContext();
        Assert.Empty(await check.Set<ChatMessageRequest>().ToArrayAsync());
        Assert.Equal(legacy.Id, (await check.Chats.SingleAsync()).Id);
        Assert.Equal(9007199254740993, (await check.ChatMessages.SingleAsync()).Id);
        Assert.Equal("legacy content", (await check.ChatMessages.SingleAsync()).Content);
        Assert.Equal(document.Id, (await check.Documents.SingleAsync()).Id);
    }

    [PostgreSqlFact]
    public async Task InitialMessageAndReservationLinkRollbackTogether()
    {
        await using var isolated = await Database.CreateAsync();
        var user = User("initial-rollback", "user");
        var chat = new Chat { UserId = user.Id, CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow };
        await using var db = isolated.CreateContext();
        await db.Database.MigrateAsync(); db.Users.Add(user); db.Chats.Add(chat); await db.SaveChangesAsync();
        var key = Guid.NewGuid(); var store = new EfMessageRequestStore(db);
        await using var lease = await store.TryAcquireAsync(chat.Id, key, default);
        Assert.NotNull(lease);
        Assert.NotNull(await store.BeginAsync(user.Id, chat.Id, key, new string('a', 64), false, default));
        var assistant = new ChatMessage { ChatId = chat.Id, Role = ChatMessageRole.Assistant, Status = ChatMessageStatus.Pending, CreatedAtUtc = DateTime.UtcNow };
        db.ChatMessages.Add(assistant);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveInitialAsync(user.Id, chat.Id, key, assistant,
            async token => { await db.SaveChangesAsync(token); throw new InvalidOperationException("simulated failure"); }, default));
        await using var check = isolated.CreateContext();
        Assert.Empty(await check.ChatMessages.AsNoTracking().Where(message => message.ChatId == chat.Id).ToListAsync());
        var request = await check.Set<ChatMessageRequest>().AsNoTracking().SingleAsync(item => item.ChatId == chat.Id && item.Key == key);
        Assert.Equal(MessageRequestStatus.Pending, request.Status);
        Assert.Null(request.AssistantMessageId);
    }

    [PostgreSqlFact]
    public async Task InterruptedRecoveryDoesNotReplaceACompletedLinkedMessage()
    {
        await using var isolated = await Database.CreateAsync();
        var user = User("completed-legacy", "user");
        var chat = new Chat { UserId = user.Id, CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow };
        await using var db = isolated.CreateContext();
        await db.Database.MigrateAsync(); db.Users.Add(user); db.Chats.Add(chat);
        var message = new ChatMessage { ChatId = chat.Id, Role = ChatMessageRole.Assistant, Status = ChatMessageStatus.Pending, CreatedAtUtc = DateTime.UtcNow };
        db.ChatMessages.Add(message); await db.SaveChangesAsync();
        var key = Guid.NewGuid(); var store = new EfMessageRequestStore(db);
        await using var lease = await store.TryAcquireAsync(chat.Id, key, default);
        Assert.NotNull(lease);
        Assert.NotNull(await store.BeginAsync(user.Id, chat.Id, key, new string('a', 64), false, default));
        Assert.True(await store.BindAsync(user.Id, chat.Id, key, message.Id, default));
        message.Content = "saved answer"; message.Status = ChatMessageStatus.Completed; await db.SaveChangesAsync();
        Assert.False(await store.InterruptAsync(user.Id, chat.Id, key, default));
        Assert.True(await store.CompleteAsync(user.Id, chat.Id, key, message.Id, null, default));
        await using var check = isolated.CreateContext();
        Assert.Equal("saved answer", (await check.ChatMessages.AsNoTracking().SingleAsync(item => item.Id == message.Id)).Content);
        Assert.Equal(MessageRequestStatus.Completed, (await check.Set<ChatMessageRequest>().AsNoTracking().SingleAsync(item => item.Key == key)).Status);
    }

    [PostgreSqlFact]
    public async Task LostAdvisorySessionDuringCommitCannotRaceRecovery()
    {
        await using var isolated = await Database.CreateAsync();
        var user = User("commit-race", "user");
        var chat = new Chat { UserId = user.Id, CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow };
        await using var first = isolated.CreateContext();
        await first.Database.MigrateAsync();
        first.Users.Add(user); first.Chats.Add(chat);
        var message = new ChatMessage { ChatId = chat.Id, Role = ChatMessageRole.Assistant, Status = ChatMessageStatus.Pending, CreatedAtUtc = DateTime.UtcNow };
        first.ChatMessages.Add(message); await first.SaveChangesAsync();
        var key = Guid.NewGuid(); var writer = new EfMessageRequestStore(first);
        await using var writerLease = await writer.TryAcquireAsync(chat.Id, key, default);
        Assert.NotNull(writerLease);
        Assert.NotNull(await writer.BeginAsync(user.Id, chat.Id, key, new string('a', 64), false, default));
        Assert.True(await writer.BindAsync(user.Id, chat.Id, key, message.Id, default));
        var staged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        message.Status = ChatMessageStatus.Completed; message.Content = "completed answer";
        var writing = writer.SaveCompletedAsync(user.Id, chat.Id, key, message.Id, async token =>
        {
            await first.SaveChangesAsync(token);
            staged.TrySetResult();
            await release.Task.WaitAsync(token);
        }, default);
        try
        {
            await staged.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await using var second = isolated.CreateContext();
            var processId = Assert.IsType<int>(writer.LeaseBackendProcessId);
            await second.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_terminate_backend({processId})");
            var recovery = new EfMessageRequestStore(second);
            IAsyncDisposable? recoveryLease = null;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (recoveryLease is null)
            {
                recoveryLease = await recovery.TryAcquireAsync(chat.Id, key, timeout.Token);
                if (recoveryLease is null) await Task.Delay(20, timeout.Token);
            }
            await using (recoveryLease)
            {
                var interrupt = recovery.InterruptAsync(user.Id, chat.Id, key, timeout.Token);
                Assert.False(interrupt.IsCompleted);
                release.TrySetResult();
                await writing;
                Assert.False(await interrupt);
                var saved = await recovery.FindAsync(user.Id, chat.Id, key, timeout.Token);
                Assert.Equal(MessageRequestStatus.Completed, saved!.Status);
                Assert.Equal(message.Id, saved.AssistantMessageId);
            }
        }
        finally { release.TrySetResult(); await writing; }
    }

    [PostgreSqlFact]
    public async Task InterruptedReservationRejectsLateMessageFinalization()
    {
        await using var isolated = await Database.CreateAsync();
        var user = User("interrupted-request", "user");
        var chat = new Chat { UserId = user.Id, CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow };
        await using var db = isolated.CreateContext();
        await db.Database.MigrateAsync();
        db.Users.Add(user); db.Chats.Add(chat);
        var message = new ChatMessage { ChatId = chat.Id, Role = ChatMessageRole.Assistant, Status = ChatMessageStatus.Pending, Content = "unverified partial", CreatedAtUtc = DateTime.UtcNow };
        db.ChatMessages.Add(message); await db.SaveChangesAsync();
        var key = Guid.NewGuid(); var store = new EfMessageRequestStore(db);
        await using var lease = await store.TryAcquireAsync(chat.Id, key, default);
        Assert.NotNull(lease);
        Assert.NotNull(await store.BeginAsync(user.Id, chat.Id, key, new string('a', 64), false, default));
        Assert.True(await store.BindAsync(user.Id, chat.Id, key, message.Id, default));
        Assert.True(await store.InterruptAsync(user.Id, chat.Id, key, default));
        var called = false;
        await Assert.ThrowsAsync<doc_reader.Application.Exceptions.MessageRequestException>(() => store.SaveCompletedAsync(
            user.Id, chat.Id, key, message.Id, _ => { called = true; return Task.CompletedTask; }, default));
        Assert.False(called);
        await using var check = isolated.CreateContext();
        var savedMessage = await check.ChatMessages.AsNoTracking().SingleAsync(item => item.Id == message.Id);
        Assert.Equal(ChatMessageStatus.Failed, savedMessage.Status);
        Assert.Empty(savedMessage.Content);
        Assert.Equal(MessageRequestFailure.Interrupted, (await check.Set<ChatMessageRequest>().AsNoTracking().SingleAsync(item => item.Key == key)).Failure);
    }

    [PostgreSqlFact]
    public async Task FailedFinalizationRollsBackMessageAndReservationTogether()
    {
        await using var isolated = await Database.CreateAsync();
        var user = User("atomic-request", "user");
        var chat = new Chat { UserId = user.Id, CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow };
        await using var db = isolated.CreateContext();
        await db.Database.MigrateAsync();
        db.Users.Add(user); db.Chats.Add(chat);
        var message = new ChatMessage { ChatId = chat.Id, Role = ChatMessageRole.Assistant, Status = ChatMessageStatus.Pending, CreatedAtUtc = DateTime.UtcNow };
        db.ChatMessages.Add(message); await db.SaveChangesAsync();
        var key = Guid.NewGuid(); var store = new EfMessageRequestStore(db);
        await using var lease = await store.TryAcquireAsync(chat.Id, key, default);
        Assert.NotNull(lease);
        Assert.NotNull(await store.BeginAsync(user.Id, chat.Id, key, new string('a', 64), false, default));
        Assert.True(await store.BindAsync(user.Id, chat.Id, key, message.Id, default));
        message.Status = ChatMessageStatus.Completed; message.Content = "not committed";
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveCompletedAsync(user.Id, chat.Id, key, message.Id,
            async token => { await db.SaveChangesAsync(token); throw new InvalidOperationException("simulated failure"); }, default));
        await using var check = isolated.CreateContext();
        var savedMessage = await check.ChatMessages.AsNoTracking().SingleAsync(item => item.Id == message.Id);
        var savedRequest = await check.Set<ChatMessageRequest>().AsNoTracking().SingleAsync(item => item.ChatId == chat.Id && item.Key == key);
        Assert.Equal(ChatMessageStatus.Pending, savedMessage.Status);
        Assert.DoesNotContain("not committed", savedMessage.Content);
        Assert.Equal(MessageRequestStatus.Pending, savedRequest.Status);
        Assert.Equal(message.Id, savedRequest.AssistantMessageId);
    }

    [PostgreSqlFact]
    public async Task LostLeaseCannotFinalizeUsingAnotherDatabaseConnection()
    {
        await using var isolated = await Database.CreateAsync();
        var user = User("lost-lease", "user");
        var chat = new Chat { UserId = user.Id, CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow };
        await using var db = isolated.CreateContext();
        await db.Database.MigrateAsync();
        db.Users.Add(user); db.Chats.Add(chat); await db.SaveChangesAsync();
        var assistant = new ChatMessage { ChatId = chat.Id, Role = ChatMessageRole.Assistant, Status = ChatMessageStatus.Pending, CreatedAtUtc = DateTime.UtcNow };
        db.ChatMessages.Add(assistant); await db.SaveChangesAsync();
        var store = new EfMessageRequestStore(db); var key = Guid.NewGuid();
        await using var lease = await store.TryAcquireAsync(chat.Id, key, default);
        Assert.NotNull(lease);
        Assert.NotNull(await store.BeginAsync(user.Id, chat.Id, key, new string('a', 64), false, default));
        var processId = Assert.IsType<int>(store.LeaseBackendProcessId);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_terminate_backend({processId})");
        await Assert.ThrowsAnyAsync<Exception>(() => store.BindAsync(user.Id, chat.Id, key, assistant.Id, default));
        await Assert.ThrowsAnyAsync<Exception>(() => store.CompleteAsync(user.Id, chat.Id, key, null, MessageRequestFailure.Interrupted, default));
        var saved = await store.FindAsync(user.Id, chat.Id, key, default);
        Assert.Equal(MessageRequestStatus.Pending, saved!.Status);
    }

    [PostgreSqlFact]
    public async Task CompletionRequiresTheBoundCompletedAssistantFromTheSameChat()
    {
        await using var isolated = await Database.CreateAsync();
        var user = User("bound-request", "user");
        var chat = new Chat { UserId = user.Id, CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow };
        await using var db = isolated.CreateContext();
        await db.Database.MigrateAsync();
        db.Users.Add(user); db.Chats.Add(chat);
        var pending = new ChatMessage { ChatId = chat.Id, Role = ChatMessageRole.Assistant, Status = ChatMessageStatus.Pending, CreatedAtUtc = DateTime.UtcNow };
        var unrelated = new ChatMessage { ChatId = chat.Id, Role = ChatMessageRole.Assistant, Status = ChatMessageStatus.Completed, CreatedAtUtc = DateTime.UtcNow };
        db.ChatMessages.AddRange(pending, unrelated);
        await db.SaveChangesAsync();
        var store = new EfMessageRequestStore(db); var key = Guid.NewGuid();
        await using var lease = await store.TryAcquireAsync(chat.Id, key, default);
        Assert.NotNull(lease);
        Assert.NotNull(await store.BeginAsync(user.Id, chat.Id, key, new string('a', 64), false, default));
        Assert.False(await store.BindAsync(user.Id, chat.Id, key, unrelated.Id, default));
        Assert.True(await store.BindAsync(user.Id, chat.Id, key, pending.Id, default));
        Assert.False(await store.CompleteAsync(user.Id, chat.Id, key, unrelated.Id, null, default));
        Assert.False(await store.CompleteAsync(user.Id, chat.Id, key, pending.Id, null, default));
        pending.Status = ChatMessageStatus.Completed;
        await db.SaveChangesAsync();
        Assert.True(await store.CompleteAsync(user.Id, chat.Id, key, pending.Id, null, default));
    }

    [PostgreSqlFact]
    public async Task ConcurrentIndependentConnectionsReserveOneKeyAndConstraintsRejectInvalidRows()
    {
        await using var isolated = await Database.CreateAsync();
        var user = User("reader", "user"); var chat = new Chat { UserId = user.Id, CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow };
        await using (var db = isolated.CreateContext()) { await db.Database.MigrateAsync(); db.Users.Add(user); db.Chats.Add(chat); await db.SaveChangesAsync(); }
        var key = Guid.NewGuid(); var hash = new string('a', 64);
        async Task<bool> Reserve()
        {
            await using var db = isolated.CreateContext();
            return (await new EfMessageRequestStore(db).BeginAsync(user.Id, chat.Id, key, hash, false, default))!.IsNew;
        }
        var results = await Task.WhenAll(Reserve(), Reserve()); Assert.Single(results, created => created);
        await using (var first = isolated.CreateContext())
        await using (var second = isolated.CreateContext())
        {
            var firstStore = new EfMessageRequestStore(first);
            var secondStore = new EfMessageRequestStore(second);
            var held = await firstStore.TryAcquireAsync(chat.Id, key, default);
            Assert.NotNull(held);
            try { Assert.Null(await secondStore.TryAcquireAsync(chat.Id, key, default)); }
            finally { await held!.DisposeAsync(); }
            await using var recovered = await secondStore.TryAcquireAsync(chat.Id, key, default);
            Assert.NotNull(recovered);
        }
        await using (var db = isolated.CreateContext())
        {
            Assert.Single(await db.Set<ChatMessageRequest>().ToArrayAsync());
            Assert.Null(await new EfMessageRequestStore(db).BeginAsync(Guid.NewGuid(), chat.Id, key, hash, false, default));
        }
        await isolated.AssertDatabaseErrorAsync(db =>
        { db.Set<ChatMessageRequest>().Add(new() { ChatId = chat.Id, Key = Guid.Empty, BodyHash = hash, CreatedAtUtc = DateTime.UtcNow }); return db.SaveChangesAsync(); }, PostgresErrorCodes.CheckViolation);
        await isolated.AssertDatabaseErrorAsync(db =>
        { db.Set<ChatMessageRequest>().Add(new() { ChatId = chat.Id, Key = Guid.NewGuid(), BodyHash = "invalid", CreatedAtUtc = DateTime.UtcNow }); return db.SaveChangesAsync(); }, PostgresErrorCodes.CheckViolation);
    }

    private static async Task Login(Host host, string name)
    {
        using var response = await host.SendAsync(HttpMethod.Post, "/api/auth/login", JsonSerializer.Serialize(new { username = name, password = "REQUEST_TEST_PASSWORD" }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
    private static AppUser User(string name, string role)
    {
        var user = new AppUser { Username = name, NormalizedUsername = name.ToUpperInvariant(), Role = role };
        user.PasswordHash = new UserPasswordHasher().Hash(user, "REQUEST_TEST_PASSWORD"); return user;
    }
}
