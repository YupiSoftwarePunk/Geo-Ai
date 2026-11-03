using doc_reader.Domain.Entities;

namespace doc_reader.Application.Services;

// Generation consumes complete exchanges; the HTTP history still exposes failed/pending states.
internal static class ConversationHistory
{
    internal static async Task<IReadOnlyList<ChatMessage>> ReadablePairsAsync(IReadOnlyList<ChatMessage> messages,
        Func<IReadOnlyList<ChatMessage>, CancellationToken, Task<IReadOnlyList<ChatMessage>>> filter, CancellationToken token)
    {
        var pairs = CompletedPairs(messages);
        var allowed = (await filter(pairs, token)).Select(message => message.Id).ToHashSet();
        return pairs.Chunk(2).Where(pair => pair.All(message => allowed.Contains(message.Id))).SelectMany(pair => pair).ToArray();
    }

    internal static IReadOnlyList<ChatMessage> CompletedPairs(IReadOnlyList<ChatMessage> messages)
    {
        var result = new List<ChatMessage>();
        ChatMessage? question = null;
        foreach (var message in messages)
        {
            if (message.Role == ChatMessageRole.User)
                question = message.Status == ChatMessageStatus.Completed && !string.IsNullOrWhiteSpace(message.Content) ? message : null;
            else
            {
                if (question is not null && message.Role == ChatMessageRole.Assistant &&
                    message.Status == ChatMessageStatus.Completed && !string.IsNullOrWhiteSpace(message.Content))
                { result.Add(question); result.Add(message); }
                question = null;
            }
        }
        return result;
    }
}
