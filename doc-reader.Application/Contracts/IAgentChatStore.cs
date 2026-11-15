using doc_reader.Domain.Entities;

namespace doc_reader.Application.Contracts;

public interface IAgentChatStore
{
    // Select the latest active/assigned configuration and insert the binding in one database statement.
    Task<Chat?> CreateAsync(Guid ownerId, Guid agentId, string title, CancellationToken token);
    Task<IReadOnlyList<Chat>> ListAsync(Guid ownerId, int offset, int limit, CancellationToken token);
    Task<Chat?> FindAsync(Guid ownerId, Guid chatId, CancellationToken token);
    Task<Chat?> RenameAsync(Guid ownerId, Guid chatId, string title, CancellationToken token);
    Task<bool> DeleteAsync(Guid ownerId, Guid chatId, CancellationToken token);
    Task<IReadOnlyList<ChatMessage>?> GetMessagesAsync(Guid ownerId, Guid chatId, long? beforeId, int? limit, CancellationToken token);
    // Implementations used for export must enforce the byte limit before materializing message bodies.
    Task<IReadOnlyList<ChatMessage>?> GetExportMessagesAsync(Guid ownerId, Guid chatId, int maxMessages, int maxBytes, CancellationToken token) =>
        throw new doc_reader.Application.Exceptions.FeatureNotConfiguredException();
}
