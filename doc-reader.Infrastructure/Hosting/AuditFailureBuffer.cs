using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using doc_reader.Application.Contracts;
using doc_reader.Application.Models;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace doc_reader.Infrastructure.Hosting;

public sealed record AuditFailureBufferOptions(long? MaxBytes);

// One encrypted, atomically renamed record per event. A directory lease prevents
// multiple processes from racing capacity checks or replaying the same directory.
public sealed class AuditFailureBuffer : IAuditFailureBuffer, IDisposable
{
    private readonly string directory;
    private readonly long? maxBytes;
    private readonly IDataProtector protector;
    private readonly FileStream lease;
    private readonly object gate = new();
    private long rejected;
    private static readonly Regex TemporaryName = new(@"\A[0-9a-f]{32}\.[0-9a-f]{32}\.tmp\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    public AuditFailureBuffer(string directory, IDataProtectionProvider protection, long? maxBytes = null)
    {
        if (string.IsNullOrWhiteSpace(directory) || maxBytes is <= 0) throw new ArgumentException("Invalid audit outbox settings.");
        this.directory = Path.GetFullPath(directory);
        this.maxBytes = maxBytes;
        Directory.CreateDirectory(this.directory);
        if ((File.GetAttributes(this.directory) & FileAttributes.ReparsePoint) != 0) throw new IOException("Audit outbox directory must not be a link.");
        protector = protection.CreateProtector("doc-reader.audit-failure-outbox.v1");
        lease = new FileStream(Path.Combine(this.directory, ".outbox.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            foreach (var path in Directory.EnumerateFiles(this.directory, "*.tmp"))
                if (TemporaryName.IsMatch(Path.GetFileName(path))) File.Delete(path);
        }
        catch { lease.Dispose(); throw; }
    }
    public long RejectedCount => Interlocked.Read(ref rejected);
    public long PendingCount { get { lock (gate) return EventFiles().LongCount(); } }
    public bool TryEnqueue(AuditFailureEntry entry)
    {
        string? temp = null;
        try
        {
            if (entry.Id == Guid.Empty || entry.ActorUserId == Guid.Empty || entry.OccurredAtUtc.Kind != DateTimeKind.Utc ||
                string.IsNullOrWhiteSpace(entry.RequestId) || entry.RequestId.Length > 64 ||
                entry.RequestId.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_' or '.')))
                throw new ArgumentException("Invalid audit event metadata.");
            var bytes = Encoding.UTF8.GetBytes(protector.Protect(JsonSerializer.Serialize(entry)));
            lock (gate)
            {
                var target = EventPath(entry.Id);
                if (File.Exists(target)) return true;
                if (maxBytes.HasValue && (bytes.LongLength > maxBytes.Value || EventFiles().Sum(path => new FileInfo(path).Length) > maxBytes.Value - bytes.LongLength))
                    throw new IOException("Audit outbox storage limit reached.");
                temp = Path.Combine(directory, entry.Id.ToString("N") + "." + Guid.NewGuid().ToString("N") + ".tmp");
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                { file.Write(bytes); file.Flush(flushToDisk: true); }
                File.Move(temp, target); temp = null;
            }
            return true;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (temp is not null) try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            Interlocked.Increment(ref rejected); return false;
        }
    }
    internal AuditFailureEntry? Peek()
    {
        lock (gate)
        {
            var path = EventFiles().Order(StringComparer.Ordinal).FirstOrDefault();
            if (path is null) return null;
            var id = Guid.ParseExact(Path.GetFileNameWithoutExtension(path), "N");
            var encoded = File.ReadAllText(path, Encoding.UTF8);
            var entry = JsonSerializer.Deserialize<AuditFailureEntry>(protector.Unprotect(encoded)) ?? throw new InvalidDataException("Invalid audit outbox record.");
            if (entry.Id != id) throw new InvalidDataException("Audit outbox identity mismatch.");
            return entry;
        }
    }
    public void Acknowledge(Guid id)
    {
        lock (gate) File.Delete(EventPath(id));
    }
    private string EventPath(Guid id) => Path.Combine(directory, id.ToString("N") + ".event");
    private IEnumerable<string> EventFiles() => Directory.EnumerateFiles(directory, "*.event")
        .Where(path => Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id) &&
            string.Equals(Path.GetFileName(path), id.ToString("N") + ".event", StringComparison.Ordinal));
    public void Dispose() => lease.Dispose();
}

public sealed class AuditFailureRetryWorker(AuditFailureBuffer buffer, IServiceScopeFactory scopes,
    doc_reader.Infrastructure.Configuration.BackendOptions options, ILogger<AuditFailureRetryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var entry = buffer.Peek();
                    if (entry is null) { await Task.Delay(options.DocumentWorkerPollInterval, stoppingToken); continue; }
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<IAuditFailureWriter>().WriteEventAsync(entry, stoppingToken);
                    buffer.Acknowledge(entry.Id);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
                catch (Exception)
                {
                    try { logger.LogWarning(new EventId(9102), "Audit event pending retry."); } catch (Exception) { }
                    await Task.Delay(options.DocumentWorkerPollInterval, stoppingToken);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
