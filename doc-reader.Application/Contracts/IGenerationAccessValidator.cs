namespace doc_reader.Application.Contracts;

public interface IGenerationAccessValidator
{
    Task ValidateAsync(Guid userId, Guid sessionId, Guid? chatId, CancellationToken token);
    Task ValidateAgentAsync(Guid userId, Guid sessionId, Guid chatId, Guid versionId, CancellationToken token);
}
