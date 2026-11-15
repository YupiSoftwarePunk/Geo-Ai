using doc_reader.Application.Contracts;
using doc_reader.Application.Models;
using doc_reader.Application.Options;
using doc_reader.Application.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace doc_reader.Tests;

public sealed class ChatServiceConcurrencyTests
{
    [Fact]
    public async Task MissingPromptLimitFailsClosedForDirectServiceCall()
    {
        var state = new ApplicationServicesTests.State();
        var generator = new ApplicationServicesTests.FakeGenerator();
        var service = new ChatService(state, generator, new ChatHistoryOptions(12), PaginationOptions.Default,
            NullLogger<ChatService>.Instance, state, new ApplicationServicesTests.FakeDocuments(), new AllowGenerationAccess(),
            new ImmediateInferenceExecutor());
        var chat = await service.CreateAsync(null, default);
        await Assert.ThrowsAsync<doc_reader.Application.Exceptions.FeatureNotConfiguredException>(async () =>
            await service.SendMessageAsync(chat.Id, "question", false, null, default));
        Assert.Empty(state.Messages);
        Assert.Equal(0, generator.Calls);
    }

    [Fact]
    public async Task OversizedPromptIsRejectedBeforeReservationOrMessageCreation()
    {
        var state = new ApplicationServicesTests.State();
        var generator = new ApplicationServicesTests.FakeGenerator();
        var service = new ChatService(state, generator, new ChatHistoryOptions(12), PaginationOptions.Default,
            NullLogger<ChatService>.Instance, state, new ApplicationServicesTests.FakeDocuments(), new AllowGenerationAccess(),
            new ImmediateInferenceExecutor(), inputLimits: new PromptInputLimits(16, 4, 2));
        var chat = await service.CreateAsync(null, default);
        await Assert.ThrowsAsync<doc_reader.Application.Exceptions.ContextLimitExceededException>(async () =>
            await service.SendMessageAsync(chat.Id, "12345678901", false, null, default, idempotencyKey: Guid.NewGuid()));
        Assert.Empty(state.Messages);
        Assert.Equal(0, generator.Calls);
    }

    [Fact]
    public async Task DifferentServiceInstancesSerializeMessagesOfSameChat()
    {
        var state = new ApplicationServicesTests.State();
        var generator = new PausingGenerator();
        var firstService = Service(state, generator);
        var chat = await firstService.CreateAsync(null, default);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var first = firstService.SendMessageAsync(chat.Id, "first", false, null, deadline.Token);
        await generator.Entered.Task.WaitAsync(deadline.Token);
        var secondGenerator = new ApplicationServicesTests.FakeGenerator();
        var second = Service(state, secondGenerator).SendMessageAsync(chat.Id, "second", false, null, deadline.Token);
        try
        {
            Assert.False(second.IsCompleted);
            Assert.Equal(0, secondGenerator.Calls);
            Assert.Equal(2, state.Messages.Count);
        }
        finally { generator.Continue.TrySetResult(); }
        await Task.WhenAll(first, second).WaitAsync(deadline.Token);
        Assert.Equal(4, state.Messages.Count);
        Assert.Equal(new[] { "first", "answer" }, secondGenerator.History.Select(turn => turn.Content));
    }

    [Fact]
    public async Task GenerationFailureReleasesChatForNextRequest()
    {
        var state = new ApplicationServicesTests.State();
        var failed = Service(state, new ApplicationServicesTests.FakeGenerator { Error = new InvalidOperationException("synthetic failure") });
        var chat = await failed.CreateAsync(null, default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => failed.SendMessageAsync(chat.Id, "first", false, null, default));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var answer = await Service(state, new ApplicationServicesTests.FakeGenerator()).SendMessageAsync(chat.Id, "retry", false, null, deadline.Token);
        Assert.Equal("completed", answer!.Status);
        Assert.Equal(4, state.Messages.Count);
    }

    private static ChatService Service(ApplicationServicesTests.State state, IAnswerGenerator generator) =>
        new(state, generator, new ChatHistoryOptions(12), PaginationOptions.Default,
            NullLogger<ChatService>.Instance, state, new ApplicationServicesTests.FakeDocuments(), new AllowGenerationAccess(), new ImmediateInferenceExecutor(), inputLimits: TestPromptLimits.Default);

    private sealed class PausingGenerator : IAnswerGenerator
    {
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Continue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<string> QueryModelAsync(string prompt, CancellationToken cancellationToken = default, Func<CancellationToken, Task>? validateAccess = null) => throw new NotSupportedException();
        public Task<string> QueryDocumentsAsync(string prompt, IReadOnlyList<SourceDocument> documents, CancellationToken cancellationToken = default, Func<CancellationToken, Task>? validateAccess = null) => throw new NotSupportedException();
        public async Task<ChatAnswer> AnswerInConversationAsync(string prompt, IReadOnlyList<ConversationTurn> history,
            bool useDocuments, IReadOnlyList<SourceDocument> documents, int? contextTokens = null, CancellationToken cancellationToken = default, Func<CancellationToken, Task>? validateAccess = null, Func<string, CancellationToken, Task>? onDelta = null)
        {
            Entered.TrySetResult();
            await Continue.Task.WaitAsync(cancellationToken);
            return new ChatAnswer("answer", false, 0, []);
        }
    }
}
