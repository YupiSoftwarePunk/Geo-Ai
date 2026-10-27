using doc_reader.Domain.Entities;

namespace doc_reader.Application.Contracts;

public interface IAgentChatStore
{
    // Select the latest active/assigned configuration and insert the binding in one database statement.
    Task<Chat?> CreateAsync(Guid ownerId, Guid agentId, string title, CancellationToken token);
}
