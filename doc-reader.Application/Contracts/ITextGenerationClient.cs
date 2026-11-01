using doc_reader.Application.Models;

namespace doc_reader.Application.Contracts;

public interface ITextGenerationClient
{
    Task<string> GenerateAsync(string prompt, TextGenerationOptions options, CancellationToken token);
    Task<string> ChatAsync(IReadOnlyList<ConversationTurn> messages, TextGenerationOptions options, CancellationToken token,
        Func<string, CancellationToken, Task>? onDelta = null);
}
