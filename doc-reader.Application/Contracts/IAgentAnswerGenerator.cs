using doc_reader.Application.Models;

namespace doc_reader.Application.Contracts;

public interface IAgentAnswerGenerator
{
    Task<ChatAnswer> AnswerForAgentAsync(AgentGenerationSettings settings, string prompt, IReadOnlyList<ConversationTurn> history,
        bool useDocuments, IReadOnlyList<SourceDocument> documents, Func<CancellationToken, Task> validateAccess, CancellationToken token);
}
