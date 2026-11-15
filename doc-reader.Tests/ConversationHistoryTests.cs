using doc_reader.Application.Options;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace doc_reader.Tests;

public sealed class ConversationHistoryTests
{
    [Fact]
    public async Task FailedAndPendingQuestionsAndAnswersDoNotEnterNextOrdinaryGeneration()
    {
        var state = new ApplicationServicesTests.State(); var generator = new ApplicationServicesTests.FakeGenerator();
        var service = new ChatService(state, generator, new(12), PaginationOptions.Default, NullLogger<ChatService>.Instance,
            state, new ApplicationServicesTests.FakeDocuments(), new AllowGenerationAccess(), new ImmediateInferenceExecutor(), inputLimits: TestPromptLimits.Default);
        var chat = await service.CreateAsync(null, default);
        await service.SendMessageAsync(chat.Id, "successful question", false, null, default);
        state.AddMessages(Message(chat.Id, ChatMessageRole.User, ChatMessageStatus.Completed, "failed question"),
            Message(chat.Id, ChatMessageRole.Assistant, ChatMessageStatus.Failed, "failed prefix"),
            Message(chat.Id, ChatMessageRole.User, ChatMessageStatus.Completed, "pending question"),
            Message(chat.Id, ChatMessageRole.Assistant, ChatMessageStatus.Pending, "pending prefix"));
        await service.SendMessageAsync(chat.Id, "new question", false, null, default);
        Assert.Equal(new[] { "successful question", "answer" }, generator.History.Select(turn => turn.Content));
        // Exclusion from inference never deletes the failed/pending states from the visible history.
        Assert.Contains(state.Messages, message => message.Content == "failed prefix" && message.Status == ChatMessageStatus.Failed);
        Assert.Contains(state.Messages, message => message.Content == "pending prefix" && message.Status == ChatMessageStatus.Pending);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task RemovingEitherSideOfAnExchangeNeverRePairsDifferentQuestionsAndAnswers(int excluded)
    {
        var chat = Guid.NewGuid();
        ChatMessage[] rows = [Message(chat, ChatMessageRole.User, ChatMessageStatus.Completed, "first question"),
            Message(chat, ChatMessageRole.Assistant, ChatMessageStatus.Completed, "first answer"),
            Message(chat, ChatMessageRole.User, ChatMessageStatus.Completed, "second question"),
            Message(chat, ChatMessageRole.Assistant, ChatMessageStatus.Completed, "second answer")];
        for (var i = 0; i < rows.Length; i++) rows[i].Id = i + 1;
        var result = await ConversationHistory.ReadablePairsAsync(rows,
            (messages, _) => Task.FromResult<IReadOnlyList<ChatMessage>>(messages.Where(message => message.Id != excluded).ToArray()), default);
        Assert.Equal(excluded <= 2 ? new[] { "second question", "second answer" } : new[] { "first question", "first answer" }, result.Select(message => message.Content));
    }

    private static ChatMessage Message(Guid chat, ChatMessageRole role, ChatMessageStatus status, string content) =>
        new() { ChatId = chat, Role = role, Status = status, Content = content, DocumentAccessTracked = true, CreatedAtUtc = DateTime.UtcNow };
}
