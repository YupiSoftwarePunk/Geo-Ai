using doc_reader.Application.Contracts;

namespace doc_reader.Tests;

// For isolated use-case tests without accounts. HTTP/SQL tests use the real validator.
internal sealed class AllowGenerationAccess : IGenerationAccessValidator
{
    public Task ValidateAsync(Guid userId, Guid sessionId, Guid? chatId, CancellationToken token) => Task.CompletedTask;
}
