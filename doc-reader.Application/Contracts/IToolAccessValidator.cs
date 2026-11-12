namespace doc_reader.Application.Contracts;

public interface IToolAccessValidator
{
    Task ValidateAsync(Guid userId, Guid sessionId, Guid chatId, string toolName, CancellationToken token);
}
