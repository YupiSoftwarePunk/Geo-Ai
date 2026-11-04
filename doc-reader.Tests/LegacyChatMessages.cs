using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace doc_reader.Tests;

// Migration fixtures must use the historical columns, not today's EF insert model.
internal static class LegacyChatMessages
{
    internal static async Task InsertAsync(ChatDbContext database, IEnumerable<ChatMessage> messages)
    {
        foreach (var message in messages)
        {
            await database.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO chat_messages ("Id","ChatId","Role","Content","CreatedAtUtc","UsedDocuments","DocumentsSearched","Sources","Status","Error","DocumentAccessTracked")
                VALUES ({message.Id},{message.ChatId},{message.Role.ToString()},{message.Content},{message.CreatedAtUtc},
                    {message.UsedDocuments},{message.DocumentsSearched},{message.Sources},{message.Status.ToString()},{message.Error},{message.DocumentAccessTracked})
                """);
            foreach (var reference in message.DocumentReferences) reference.MessageId = message.Id;
            database.Set<MessageDocumentReference>().AddRange(message.DocumentReferences);
        }
        await database.SaveChangesAsync();
    }
}
