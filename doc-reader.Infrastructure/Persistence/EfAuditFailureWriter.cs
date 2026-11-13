using doc_reader.Application.Contracts;
using doc_reader.Application.Models;
using Microsoft.EntityFrameworkCore;

namespace doc_reader.Infrastructure.Persistence;

public sealed class EfAuditFailureWriter(ChatDbContext database) : IAuditFailureWriter
{
    public Task WriteAsync(Guid? actorId, string requestId, CancellationToken token) =>
        WriteEventAsync(new AuditFailureEntry(Guid.NewGuid(), actorId, requestId, DateTime.UtcNow), token);

    public async Task WriteEventAsync(AuditFailureEntry entry, CancellationToken token)
    {
        // Stable ID makes replay idempotent even if the first commit succeeded but its acknowledgement was lost.
        await database.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO audit_events ("Id", "ActorUserId", "Action", "EntityType", "EntityId", "OccurredAtUtc", "RequestId", "Changes")
            SELECT {entry.Id}, CASE WHEN EXISTS (SELECT 1 FROM users WHERE "Id" = CAST({entry.ActorUserId} AS uuid)) THEN CAST({entry.ActorUserId} AS uuid) ELSE NULL END,
                'system.error', 'system', 'request', {entry.OccurredAtUtc}, {entry.RequestId}, NULL
            ON CONFLICT ("Id") DO NOTHING
            """, token);
    }
}
