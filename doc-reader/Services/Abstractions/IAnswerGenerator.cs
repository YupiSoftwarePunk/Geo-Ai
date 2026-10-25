using doc_reader.Models;

namespace doc_reader.Services.Abstractions;

public interface IAnswerGenerator
{
    Task<string> QueryModelAsync(string prompt, CancellationToken cancellationToken = default);
    Task<string> QueryDocumentsAsync(string prompt, IReadOnlyList<SourceDocument> documents, CancellationToken cancellationToken = default);
    Task<ChatAnswer> AnswerInConversationAsync(string prompt, IReadOnlyList<ConversationTurn> history, bool useDocuments,
        IReadOnlyList<SourceDocument> documents, int? contextTokens = null, CancellationToken cancellationToken = default);
}
