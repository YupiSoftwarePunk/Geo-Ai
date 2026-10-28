using doc_reader.Application.Models;

namespace doc_reader.Application.Contracts;

public interface IAnswerGenerator
{
    Task<string> QueryModelAsync(string prompt, CancellationToken cancellationToken = default);
    Task<string> QueryDocumentsAsync(string prompt, IReadOnlyList<SourceDocument> documents, CancellationToken cancellationToken = default);
    Task<ChatAnswer> AnswerInConversationAsync(string prompt, IReadOnlyList<ConversationTurn> history, bool useDocuments,
        IReadOnlyList<SourceDocument> documents, int? contextTokens = null, CancellationToken cancellationToken = default,
        Func<string, CancellationToken, Task>? onDelta = null);
}
