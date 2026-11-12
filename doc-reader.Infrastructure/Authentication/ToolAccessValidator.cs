using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using Microsoft.Extensions.DependencyInjection;

namespace doc_reader.Infrastructure.Authentication;

// A fresh scope ensures a change to an agent's current permissions is observed.
public sealed class ToolAccessValidator(IServiceScopeFactory scopes, IGenerationAccessValidator generation) : IToolAccessValidator
{
    public async Task ValidateAsync(Guid userId, Guid sessionId, Guid chatId, string toolName, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IAgentMessageStore>();
        var conversation = await store.FindExecutableAsync(userId, chatId, token);
        if (conversation is null) throw new ResourceAccessDeniedException();
        await generation.ValidateAgentAsync(userId, sessionId, chatId, conversation.Version.Id, token);
        var current = await scope.ServiceProvider.GetRequiredService<IAgentConfigurationStore>()
            .GetAvailableAsync(userId, conversation.Version.AgentId, token);
        if (current is null || !conversation.Version.AllowedTools.Contains(toolName, StringComparer.Ordinal) ||
            !current.AllowedTools.Contains(toolName, StringComparer.Ordinal)) throw new ResourceAccessDeniedException();
    }
}
