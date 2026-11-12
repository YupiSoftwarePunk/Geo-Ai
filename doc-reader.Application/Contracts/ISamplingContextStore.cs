using System.Text.Json;

namespace doc_reader.Application.Contracts;

public sealed record StoredSamplingContext(Guid DocumentId, string ContentHash, string? ExtractionKey, JsonElement Result);

public interface ISamplingContextStore
{
    Task SaveAsync(Guid userId, Guid chatId, StoredSamplingContext context, CancellationToken token);
    Task<StoredSamplingContext?> ReadAsync(Guid userId, Guid chatId, CancellationToken token);
}
