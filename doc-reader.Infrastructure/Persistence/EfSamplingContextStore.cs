using System.Text.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace doc_reader.Infrastructure.Persistence;

public sealed class EfSamplingContextStore(ChatDbContext database) : ISamplingContextStore
{
    public async Task SaveAsync(Guid userId, Guid chatId, StoredSamplingContext context, CancellationToken token)
    {
        var json = context.Result.GetRawText();
        var changed = await database.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO agent_sampling_contexts ("ChatId", "DocumentId", "ContentHash", "ExtractionKey", "Result")
            SELECT {chatId}, {context.DocumentId}, {context.ContentHash}, {context.ExtractionKey}, {json}::jsonb
            WHERE EXISTS (SELECT 1 FROM chats WHERE "Id" = {chatId} AND "UserId" = {userId} AND "AgentId" IS NOT NULL)
            ON CONFLICT ("ChatId") DO UPDATE SET "DocumentId" = EXCLUDED."DocumentId", "ContentHash" = EXCLUDED."ContentHash", "ExtractionKey" = EXCLUDED."ExtractionKey", "Result" = EXCLUDED."Result"
            """, token);
        if (changed != 1) throw new ResourceAccessDeniedException();
    }

    public async Task<StoredSamplingContext?> ReadAsync(Guid userId, Guid chatId, CancellationToken token)
    {
        var row = await database.Set<AgentSamplingContext>().AsNoTracking()
            .Where(item => item.ChatId == chatId && database.Chats.Any(chat => chat.Id == chatId && chat.UserId == userId && chat.AgentId != null))
            .SingleOrDefaultAsync(token);
        if (row is null) return null;
        using var json = JsonDocument.Parse(row.Result);
        return new(row.DocumentId, row.ContentHash, row.ExtractionKey, json.RootElement.Clone());
    }
}
