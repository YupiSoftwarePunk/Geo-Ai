using doc_reader.Application.Exceptions;
using doc_reader.Domain.Authorization;
using Microsoft.EntityFrameworkCore;

namespace doc_reader.Infrastructure.Persistence;

internal static class ConfigurationWriteAuthorization
{
    // Call inside the write transaction. Role changes/deletion wait until configuration and audit commit.
    public static async Task RequireAdministratorAsync(ChatDbContext database, Guid actorId, CancellationToken token)
    {
        var actor = await database.Users.FromSqlInterpolated($"SELECT * FROM users WHERE \"Id\" = {actorId} FOR SHARE")
            .AsNoTracking().SingleOrDefaultAsync(token);
        if (actor?.Role != SystemRoles.SystemAdmin) throw new ResourceAccessDeniedException();
    }
}
