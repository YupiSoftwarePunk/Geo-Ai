using doc_reader.Application.Models;

namespace doc_reader.Application.Contracts;

public interface IAnswerGenerator
{
    // API use cases supply a request-specific check; implementations invoke it at external-call boundaries.
    // Never store this callback in the singleton generator or share it between requests.
    Task<string> QueryModelAsync(string prompt, CancellationToken cancellationToken = default, Func<CancellationToken, Task>? validateAccess = null);
    Task<string> QueryDocumentsAsync(string prompt, IReadOnlyList<SourceDocument> documents, CancellationToken cancellationToken = default, Func<CancellationToken, Task>? validateAccess = null);
    Task<ChatAnswer> AnswerInConversationAsync(string prompt, IReadOnlyList<ConversationTurn> history, bool useDocuments,
        IReadOnlyList<SourceDocument> documents, int? contextTokens = null, CancellationToken cancellationToken = default, Func<CancellationToken, Task>? validateAccess = null,
        Func<string, CancellationToken, Task>? onDelta = null);
}
