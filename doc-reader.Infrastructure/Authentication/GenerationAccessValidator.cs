using doc_reader.Application.Authorization;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;

namespace doc_reader.Infrastructure.Authentication;

// A fresh scope prevents a long-running request from trusting tracked account/chat entities.
public sealed class GenerationAccessValidator(IServiceScopeFactory scopes, TimeProvider clock) : IGenerationAccessValidator
{
    public async Task ValidateAsync(Guid userId, Guid sessionId, Guid? chatId, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var accounts = scope.ServiceProvider.GetRequiredService<IAccountStore>();
        if (!await accounts.IsSessionValidAsync(userId, sessionId, clock.GetUtcNow().UtcDateTime, token)) throw new ResourceAccessDeniedException();
        var user = await accounts.FindByIdAsync(userId, token);
        if (user is null || !Permissions.Allows(user.Role, Permissions.UseOwnChats)) throw new ResourceAccessDeniedException();
        if (chatId.HasValue && await scope.ServiceProvider.GetRequiredService<IChatStore>().FindOwnedAsync(userId, chatId.Value, token) is null)
            throw new ResourceAccessDeniedException();
    }
}
