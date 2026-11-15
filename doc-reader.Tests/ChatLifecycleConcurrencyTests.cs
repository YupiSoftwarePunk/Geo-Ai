using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Application.Options;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace doc_reader.Tests;

public sealed class ChatLifecycleConcurrencyTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OrdinaryDeleteWaitsForSendAndCanBeCanceled(bool cancel)
    {
        var state = new ApplicationServicesTests.State();
        var entered = Signal(); var release = Signal();
        var generator = new ApplicationServicesTests.FakeGenerator
        {
            OnStream = async (_, token) => { entered.TrySetResult(); await release.Task.WaitAsync(token); }
        };
        var service = new ChatService(state, generator, new(12), PaginationOptions.Default, NullLogger<ChatService>.Instance,
            state, new ApplicationServicesTests.FakeDocuments(), new AllowGenerationAccess(), new ImmediateInferenceExecutor(), inputLimits: TestPromptLimits.Default);
        var chat = await service.CreateAsync("original", default);
        var sending = service.SendMessageAsync(chat.Id, "question", false, null, default, (_, _) => Task.CompletedTask);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using var cancellation = new CancellationTokenSource();
        var deleting = service.DeleteAsync(chat.Id, cancellation.Token);
        Assert.False(deleting.IsCompleted);
        try
        {
            if (cancel)
            {
                cancellation.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => deleting);
                Assert.Single(state.Chats);
            }
        }
        finally { release.TrySetResult(); }
        Assert.Equal("completed", (await sending)!.Status);
        if (!cancel) { Assert.True(await deleting); Assert.Empty(state.Chats); }
        else Assert.True(await service.DeleteAsync(chat.Id, default));
        Assert.False(await service.DeleteAsync(chat.Id, default));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AgentMutationWaitsForActualSendAndCanBeCanceled(bool delete, bool cancel)
    {
        var fixture = new AgentFixture();
        var sending = fixture.Sender.SendAsync(fixture.Store.Chat.Id, "question", false, default);
        await fixture.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using var cancellation = new CancellationTokenSource();
        var mutation = fixture.Mutate(delete, cancellation.Token);
        Assert.False(mutation.IsCompleted);
        try
        {
            if (cancel)
            {
                cancellation.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => mutation);
                Assert.True(fixture.Store.Exists); Assert.Equal("original", fixture.Store.Chat.Title);
            }
        }
        finally { fixture.Release.TrySetResult(); }
        Assert.Equal("completed", (await sending)!.Status);
        if (!cancel) await mutation;
        else await fixture.Mutate(delete, default);
        Assert.Equal(!delete, fixture.Store.Exists);
        if (!delete) Assert.Equal("renamed", fixture.Store.Chat.Title);
        Assert.All(fixture.Store.Messages, message => Assert.Equal(ChatMessageStatus.Completed, message.Status));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SessionRevokedDuringAgentSendPreventsWaitingMutation(bool delete)
    {
        var fixture = new AgentFixture();
        var sending = fixture.Sender.SendAsync(fixture.Store.Chat.Id, "question", false, default);
        await fixture.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var mutation = fixture.Mutate(delete, default);
        Assert.False(mutation.IsCompleted);
        fixture.Access.Allowed = false;
        fixture.Release.TrySetResult();
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => sending);
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => mutation);
        Assert.True(fixture.Store.Exists); Assert.Equal("original", fixture.Store.Chat.Title);
        Assert.Equal(ChatMessageStatus.Failed, fixture.Store.Messages.Single(message => message.Role == ChatMessageRole.Assistant).Status);
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class AgentFixture
    {
        internal readonly AgentStore Store = new();
        internal readonly Access Access = new();
        internal readonly TaskCompletionSource Entered = Signal(), Release = Signal();
        internal readonly AgentMessageService Sender;
        private readonly AgentChatService chats;
        internal AgentFixture()
        {
            var actor = new ApplicationServicesTests.State();
            var documents = new ApplicationServicesTests.FakeDocuments();
            Sender = new(Store, new Generator(Entered, Release), new EmptyAgentDocuments(), documents, Access, actor,
                new(12), NullLogger<AgentMessageService>.Instance, new ImmediateInferenceExecutor(), inputLimits: TestPromptLimits.Default);
            chats = new(Store, actor, documents, PaginationOptions.Default, new EmptyAgentDocuments(), Access);
        }
        internal async Task Mutate(bool delete, CancellationToken token)
        {
            if (delete) Assert.True(await chats.DeleteAsync(Store.Chat.Id, token));
            else Assert.NotNull(await chats.RenameAsync(Store.Chat.Id, "renamed", token));
        }
    }

    private sealed class Access : IGenerationAccessValidator
    {
        internal bool Allowed = true;
        public Task ValidateAsync(Guid user, Guid session, Guid? chat, CancellationToken token) =>
            Allowed ? Task.CompletedTask : throw new ResourceAccessDeniedException();
        public Task ValidateAgentAsync(Guid user, Guid session, Guid chat, Guid version, CancellationToken token) => ValidateAsync(user, session, chat, token);
    }

    private sealed class Generator(TaskCompletionSource entered, TaskCompletionSource release) : IAgentAnswerGenerator
    {
        public async Task<ChatAnswer> AnswerForAgentAsync(AgentGenerationSettings settings, string prompt,
            IReadOnlyList<ConversationTurn> history, bool useDocuments, IReadOnlyList<SourceDocument> documents,
            Func<CancellationToken, Task> validateAccess, CancellationToken token)
        {
            entered.TrySetResult(); await release.Task.WaitAsync(token);
            return new("answer", false, 0, []);
        }
    }

    private sealed class AgentStore : IAgentChatStore, IAgentMessageStore
    {
        internal Chat Chat { get; } = new() { AgentId = Guid.NewGuid(), AgentVersionId = Guid.NewGuid(), Title = "original", CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow };
        internal bool Exists = true;
        internal List<ChatMessage> Messages { get; } = [];
        public Task<AgentConversation?> FindExecutableAsync(Guid user, Guid chat, CancellationToken token) =>
            Task.FromResult<AgentConversation?>(Exists ? new(Chat, new() { Id = Chat.AgentVersionId!.Value, Model = "pinned" }) : null);
        public Task<Chat?> FindAsync(Guid user, Guid chat, CancellationToken token) => Task.FromResult(Exists ? Chat : null);
        public Task<Chat?> RenameAsync(Guid user, Guid chat, string title, CancellationToken token)
        { Chat.Title = title; return FindAsync(user, chat, token); }
        public Task<bool> DeleteAsync(Guid user, Guid chat, CancellationToken token)
        { var existed = Exists; Exists = false; return Task.FromResult(existed); }
        public void AddMessages(params ChatMessage[] messages)
        { foreach (var message in messages) { message.Id = Messages.Count + 1; Messages.Add(message); } }
        public Task SaveAsync(CancellationToken token)
        { Assert.True(Exists, "Deletion must not race with saving a model response."); return Task.CompletedTask; }
        public Task<IReadOnlyList<ChatMessage>> GetHistoryAsync(Guid user, Guid chat, long excluded, int limit, CancellationToken token) => Task.FromResult<IReadOnlyList<ChatMessage>>([]);
        public Task<Chat?> CreateAsync(Guid user, Guid agent, string title, CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<Chat>> ListAsync(Guid user, int offset, int limit, CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<ChatMessage>?> GetMessagesAsync(Guid user, Guid chat, long? before, int? limit, CancellationToken token) => throw new NotSupportedException();
    }
}
