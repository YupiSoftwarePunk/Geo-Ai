using doc_reader.Application.Contracts;
using doc_reader.Domain.Entities;

namespace doc_reader.Infrastructure.Persistence;

public sealed class EfAuditFailureWriter(ChatDbContext database) : IAuditFailureWriter
{
    public async Task WriteAsync(Guid? actorId, string requestId, CancellationToken token)
    {
        // Never persist exception messages, request payloads, paths, or headers.
        database.AuditEvents.Add(new AuditEvent { ActorUserId = actorId, Action = "system.error", EntityType = "system",
            EntityId = "request", RequestId = requestId, OccurredAtUtc = DateTime.UtcNow });
        await database.SaveChangesAsync(token);
    }
}
