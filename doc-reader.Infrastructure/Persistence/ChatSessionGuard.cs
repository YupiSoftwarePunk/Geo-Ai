using System.Data.Common;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace doc_reader.Infrastructure.Persistence;

// EF may reopen a broken connection. Each command on a leased context must
// therefore verify the original server-side session marker and advisory lock.
internal sealed class ChatSessionGuard : DbCommandInterceptor
{
    internal static readonly ChatSessionGuard Instance = new();
    private static readonly ConditionalWeakTable<DbConnection, Lease> leases = new();

    internal static void Register(NpgsqlConnection connection, string marker, long lockId) =>
        leases.Add(connection, new Lease(marker, lockId));
    internal static void Unregister(NpgsqlConnection connection) => leases.Remove(connection);

    internal static async Task ValidateAsync(NpgsqlConnection connection, CancellationToken token)
    {
        if (!leases.TryGetValue(connection, out var lease) || connection.State != System.Data.ConnectionState.Open)
            throw new InvalidOperationException("The chat lease is unavailable.");
        await using var command = CreateCheck(connection, lease);
        if (await command.ExecuteScalarAsync(token) is not true)
            throw new InvalidOperationException("The chat lease is unavailable.");
    }

    private static NpgsqlCommand CreateCheck(NpgsqlConnection connection, Lease lease)
    {
        var command = new NpgsqlCommand("""
            SELECT current_setting('geoai.chat_lease', true) = @marker AND EXISTS (
                SELECT 1 FROM pg_locks WHERE pid = pg_backend_pid() AND locktype = 'advisory'
                  AND granted AND mode = 'ExclusiveLock' AND objsubid = 1
                  AND classid::bigint = ((@id >> 32) & 4294967295)
                  AND objid::bigint = (@id & 4294967295))
            """, connection);
        command.Parameters.AddWithValue("marker", lease.Marker);
        command.Parameters.AddWithValue("id", lease.LockId);
        return command;
    }

    private static void Check(DbCommand command)
    {
        if (command.Connection is not NpgsqlConnection connection || !leases.TryGetValue(connection, out var lease)) return;
        using var check = CreateCheck(connection, lease);
        if (check.ExecuteScalar() is not true) throw new InvalidOperationException("The chat lease is unavailable.");
    }
    private static async Task CheckAsync(DbCommand command, CancellationToken token)
    {
        if (command.Connection is not NpgsqlConnection connection || !leases.TryGetValue(connection, out _)) return;
        await ValidateAsync(connection, token);
    }

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    { Check(command); return result; }
    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    { await CheckAsync(command, cancellationToken); return result; }
    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    { Check(command); return result; }
    public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    { await CheckAsync(command, cancellationToken); return result; }
    public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    { Check(command); return result; }
    public override async ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
    { await CheckAsync(command, cancellationToken); return result; }

    private sealed record Lease(string Marker, long LockId);
}
