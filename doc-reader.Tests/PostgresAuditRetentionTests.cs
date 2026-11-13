using doc_reader.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresAuditRetentionTests
{
    [PostgreSqlFact]
    public async Task BoundedRetentionRequiresGrantAndPreservesAppendOnlyTrigger()
    {
        await using var isolated = await Database.CreateAsync();
        var expired = new AuditEvent { Action = "test.expired", EntityType = "test", EntityId = "fixture", OccurredAtUtc = DateTime.UtcNow.AddDays(-60), RequestId = "fixture" };
        var anotherExpired = new AuditEvent { Action = "test.expired_second", EntityType = "test", EntityId = "fixture", OccurredAtUtc = DateTime.UtcNow.AddDays(-45), RequestId = "fixture" };
        var current = new AuditEvent { Action = "test.current", EntityType = "test", EntityId = "fixture", OccurredAtUtc = DateTime.UtcNow, RequestId = "fixture" };
        await using (var database = isolated.CreateContext())
        {
            await database.Database.MigrateAsync(); database.AuditEvents.AddRange(expired, anotherExpired, current); await database.SaveChangesAsync();
        }
        var role = "audit_test_" + Guid.NewGuid().ToString("N");
        await using var connection = new NpgsqlConnection(isolated.ConnectionString); await connection.OpenAsync();
        async Task<int> Execute(string sql) { await using var command = new NpgsqlCommand(sql, connection); return await command.ExecuteNonQueryAsync(); }
        async Task<object?> Scalar(string sql) { await using var command = new NpgsqlCommand(sql, connection); return await command.ExecuteScalarAsync(); }
        await Execute("INSERT INTO public.audit_retention_policy (singleton, min_retention_days, max_batch_size) VALUES (true, 30, 2)");
        await Execute($"CREATE ROLE \"{role}\" NOLOGIN");
        try
        {
            await Execute($"GRANT USAGE ON SCHEMA public TO \"{role}\"");
            await Execute($"GRANT SELECT, DELETE ON public.audit_events TO \"{role}\"");
            await Execute($"SET ROLE \"{role}\"");
            var blocked = await Assert.ThrowsAsync<PostgresException>(() => Execute("DELETE FROM public.audit_events"));
            Assert.Equal("23514", blocked.SqlState);
            var ungranted = await Assert.ThrowsAsync<PostgresException>(() => Scalar("SELECT public.audit_retention_purge(30, 1, 'retention-test')"));
            Assert.Equal("42501", ungranted.SqlState);
            await Execute("RESET ROLE");
            await Execute($"GRANT EXECUTE ON FUNCTION public.audit_retention_purge(integer, integer, text) TO \"{role}\"");
            await Execute($"SET ROLE \"{role}\"");
            var shortPeriod = await Assert.ThrowsAsync<PostgresException>(() => Scalar("SELECT public.audit_retention_purge(1, 1, 'retention-test')"));
            Assert.Equal("22023", shortPeriod.SqlState);
            var largeBatch = await Assert.ThrowsAsync<PostgresException>(() => Scalar("SELECT public.audit_retention_purge(30, 3, 'retention-test')"));
            Assert.Equal("22023", largeBatch.SqlState);
            Assert.Equal(1, (int)(await Scalar("SELECT public.audit_retention_purge(30, 1, 'retention-test')"))!);
            var stillBlocked = await Assert.ThrowsAsync<PostgresException>(() => Execute("DELETE FROM public.audit_events"));
            Assert.Equal("23514", stillBlocked.SqlState);
            await Execute("RESET ROLE");
            await using var check = isolated.CreateContext();
            Assert.False(await check.AuditEvents.AnyAsync(item => item.Id == expired.Id));
            Assert.True(await check.AuditEvents.AnyAsync(item => item.Id == anotherExpired.Id));
            Assert.True(await check.AuditEvents.AnyAsync(item => item.Id == current.Id));
            Assert.True(await check.AuditEvents.AnyAsync(item => item.Action == "audit.retention_purged" && item.RequestId == "retention-test"));
        }
        finally
        {
            await Execute("RESET ROLE");
            await Execute($"REVOKE ALL ON FUNCTION public.audit_retention_purge(integer, integer, text) FROM \"{role}\"");
            await Execute($"REVOKE ALL ON public.audit_events FROM \"{role}\"");
            await Execute($"REVOKE ALL ON SCHEMA public FROM \"{role}\"");
            await Execute($"DROP ROLE \"{role}\"");
        }
    }
}
