using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using doc_reader.Application.Contracts;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace doc_reader.Infrastructure.Persistence;

// A scoped lease shares the context's explicitly opened physical session, so
// chat persistence cannot silently move to an unrelated connection while held.
public sealed class PostgresChatOperationLock(ChatDbContext database) : IChatOperationLock
{
    private NpgsqlConnection? connection;
    private Guid activeChat;
    private int backendPid;
    private long lockId;

    public async ValueTask<IDisposable> AcquireAsync(Guid chatId, CancellationToken token)
    {
        if (chatId == Guid.Empty || connection is not null) throw new InvalidOperationException("Invalid chat lease.");
        await database.Database.OpenConnectionAsync(token);
        try
        {
            var session = (NpgsqlConnection)database.Database.GetDbConnection();
            var bytes = Encoding.UTF8.GetBytes("doc-reader.chat-operation.v1:" + chatId.ToString("N"));
            var id = BinaryPrimitives.ReadInt64BigEndian(SHA256.HashData(bytes));
            await using var command = new NpgsqlCommand("SELECT pg_advisory_lock(@id)", session) { CommandTimeout = 0 };
            command.Parameters.AddWithValue("id", id);
            await command.ExecuteNonQueryAsync(token);
            var marker = Guid.NewGuid().ToString("N");
            await using (var tag = new NpgsqlCommand("SELECT set_config('geoai.chat_lease', @marker, false)", session))
            {
                tag.Parameters.AddWithValue("marker", marker);
                await tag.ExecuteScalarAsync(token);
            }
            ChatSessionGuard.Register(session, marker, id);
            connection = session; activeChat = chatId; backendPid = session.ProcessID; lockId = id;
            return new Lease(this);
        }
        catch
        {
            // A cancellation can race successful acquisition. Do not return this
            // session to a pool where No Reset On Close might retain its lock.
            if (database.Database.GetDbConnection() is NpgsqlConnection session)
                NpgsqlConnection.ClearPool(session);
            await database.Database.CloseConnectionAsync();
            throw;
        }
    }

    public async Task ValidateAsync(Guid chatId, CancellationToken token)
    {
        var session = connection;
        if (session is null || activeChat != chatId || session.State != System.Data.ConnectionState.Open || session.ProcessID != backendPid)
            throw new InvalidOperationException("The chat lease is unavailable.");
        await ChatSessionGuard.ValidateAsync(session, token);
        if (session.State != System.Data.ConnectionState.Open || session.ProcessID != backendPid)
            throw new InvalidOperationException("The chat lease is unavailable.");
    }

    private void Release()
    {
        var session = Interlocked.Exchange(ref connection, null);
        if (session is null) return;
        ChatSessionGuard.Unregister(session);
        try
        {
            if (session.State == System.Data.ConnectionState.Open && session.ProcessID == backendPid)
            {
                using var command = new NpgsqlCommand("SELECT pg_advisory_unlock(@id)", session);
                command.Parameters.AddWithValue("id", lockId);
                if (command.ExecuteScalar() is not true) NpgsqlConnection.ClearPool(session);
            }
            else NpgsqlConnection.ClearPool(session);
        }
        catch (Exception) { NpgsqlConnection.ClearPool(session); }
        finally { database.Database.CloseConnection(); }
    }

    private sealed class Lease(PostgresChatOperationLock owner) : IDisposable
    {
        private PostgresChatOperationLock? current = owner;
        public void Dispose() => Interlocked.Exchange(ref current, null)?.Release();
    }
}
