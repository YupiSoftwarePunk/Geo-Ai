using doc_reader.Application.Contracts;
using doc_reader.Application.Models;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace doc_reader.Tests;

public sealed class AgentMessageFailureTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailureOrCancellationPersistsEmptyFailedAnswerWithIndependentToken(bool cancellation)
    {
        var store = new Store();
        using var source = new CancellationTokenSource();
        var generator = new Generator(cancellation ? source.Cancel : null);
        var service = new AgentMessageService(store, generator, new EmptyAgentDocuments(), new ApplicationServicesTests.FakeDocuments(),
            new AllowGenerationAccess(), new ApplicationServicesTests.State(), new(12), NullLogger<AgentMessageService>.Instance, new ImmediateInferenceExecutor(), inputLimits: TestPromptLimits.Default);
        await Assert.ThrowsAnyAsync<Exception>(() => service.SendAsync(store.Conversation.Chat.Id, "question", false, source.Token));
        var assistant = Assert.Single(store.Messages, message => message.Role == ChatMessageRole.Assistant);
        Assert.Equal(ChatMessageStatus.Failed, assistant.Status);
        Assert.Empty(assistant.Content); Assert.Empty(assistant.Sources); Assert.Equal(0, assistant.DocumentsSearched);
        Assert.Equal(CancellationToken.None, store.LastToken);
        Assert.Equal(cancellation, source.IsCancellationRequested);
    }

    private sealed class Generator(Action? cancel) : IAgentAnswerGenerator
    {
        public async Task<ChatAnswer> AnswerForAgentAsync(AgentGenerationSettings settings, string prompt, IReadOnlyList<ConversationTurn> history,
            bool useDocuments, IReadOnlyList<SourceDocument> documents, Func<CancellationToken, Task> validateAccess, CancellationToken token)
        {
            await validateAccess(token); cancel?.Invoke(); token.ThrowIfCancellationRequested();
            return new("PRIVATE_UNISSUED_RESPONSE", false, 0, []);
        }
    }
    private sealed class Store : IAgentMessageStore
    {
        internal AgentConversation Conversation { get; } = new(new() { AgentId = Guid.NewGuid(), AgentVersionId = Guid.NewGuid() }, new() { Model = "pinned" });
        internal List<ChatMessage> Messages { get; } = [];
        internal CancellationToken LastToken { get; private set; }
        private bool rejected;
        public Task<AgentConversation?> FindExecutableAsync(Guid user, Guid chat, CancellationToken token) => Task.FromResult<AgentConversation?>(Conversation);
        public Task<IReadOnlyList<ChatMessage>> GetHistoryAsync(Guid user, Guid chat, long excluded, int limit, CancellationToken token) => Task.FromResult<IReadOnlyList<ChatMessage>>([]);
        public void AddMessages(params ChatMessage[] messages) { foreach (var message in messages) { message.Id = Messages.Count + 1; Messages.Add(message); } }
        public Task SaveAsync(CancellationToken token)
        {
            LastToken = token;
            if (!rejected && Messages.Any(message => message.Role == ChatMessageRole.Assistant && message.Content.Length > 0))
            { rejected = true; throw new InvalidOperationException("synthetic final save failure"); }
            return Task.CompletedTask;
        }
    }
}
