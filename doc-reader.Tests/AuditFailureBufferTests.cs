using doc_reader.Application.Contracts;
using doc_reader.Application.Models;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Hosting;
using doc_reader.Infrastructure.Logging;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace doc_reader.Tests;

public sealed class AuditFailureBufferTests
{
    [Fact]
    public void EncryptedOutboxSurvivesReopenAndEnforcesConfiguredByteLimit()
    {
        var root = Path.Combine(Path.GetTempPath(), "audit-outbox-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var spool = Path.Combine(root, "spool"); var keys = Path.Combine(root, "keys");
            Directory.CreateDirectory(keys);
            var entry = new AuditFailureEntry(Guid.NewGuid(), Guid.NewGuid(), "request-secret-sentinel", DateTime.UtcNow);
            long length;
            using (var first = new AuditFailureBuffer(spool, DataProtectionProvider.Create(new DirectoryInfo(keys))))
            {
                Assert.True(first.TryEnqueue(entry));
                var path = Assert.Single(Directory.GetFiles(spool, "*.event"));
                var content = File.ReadAllText(path);
                Assert.DoesNotContain("request-secret-sentinel", content);
                Assert.DoesNotContain(entry.ActorUserId.ToString()!, content);
                length = new FileInfo(path).Length;
            }
            using var reopened = new AuditFailureBuffer(spool, DataProtectionProvider.Create(new DirectoryInfo(keys)), length);
            Assert.Equal(entry, reopened.Peek());
            Assert.False(reopened.TryEnqueue(new(Guid.NewGuid(), null, "second", DateTime.UtcNow)));
            Assert.Equal(1, reopened.PendingCount); Assert.Equal(1, reopened.RejectedCount);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void ExclusiveLeaseAndCorruptRecordDoNotSilentlyDiscardData()
    {
        var root = Path.Combine(Path.GetTempPath(), "audit-outbox-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var keys = Path.Combine(root, "keys"); var spool = Path.Combine(root, "spool"); Directory.CreateDirectory(keys);
            var entry = new AuditFailureEntry(Guid.NewGuid(), null, "request-123", DateTime.UtcNow);
            using (var first = new AuditFailureBuffer(spool, DataProtectionProvider.Create(new DirectoryInfo(keys))))
            {
                Assert.True(first.TryEnqueue(entry));
                Assert.Throws<IOException>(() => new AuditFailureBuffer(spool, DataProtectionProvider.Create(new DirectoryInfo(keys))));
            }
            var path = Assert.Single(Directory.GetFiles(spool, "*.event"));
            File.WriteAllText(path, "corrupted-record");
            using var reopened = new AuditFailureBuffer(spool, DataProtectionProvider.Create(new DirectoryInfo(keys)));
            Assert.NotNull(Record.Exception(() => reopened.Peek()));
            Assert.True(File.Exists(path));
            Assert.Equal(1, reopened.PendingCount);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task OutboxRetriesAfterRestartAndAcknowledgesOnlySuccessfulDelivery()
    {
        var root = Path.Combine(Path.GetTempPath(), "audit-outbox-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var spool = Path.Combine(root, "spool"); var keys = Path.Combine(root, "keys"); Directory.CreateDirectory(keys);
            var entry = new AuditFailureEntry(Guid.NewGuid(), Guid.NewGuid(), "request-123", DateTime.UtcNow);
            using (var first = new AuditFailureBuffer(spool, DataProtectionProvider.Create(new DirectoryInfo(keys)))) Assert.True(first.TryEnqueue(entry));
            using var reopened = new AuditFailureBuffer(spool, DataProtectionProvider.Create(new DirectoryInfo(keys))); var writer = new TransientWriter();
            await using var provider = new ServiceCollection().AddSingleton<IAuditFailureWriter>(writer).BuildServiceProvider();
            var options = BackendOptions.Read(new ConfigurationBuilder().Build(), root) with { DocumentWorkerPollInterval = TimeSpan.FromMilliseconds(5) };
            using var worker = new AuditFailureRetryWorker(reopened, provider.GetRequiredService<IServiceScopeFactory>(), options, NullLogger<AuditFailureRetryWorker>.Instance);
            await worker.StartAsync(default);
            try
            {
                Assert.Equal(entry, await writer.Completed.Task.WaitAsync(TimeSpan.FromSeconds(10)));
                Assert.Equal(3, writer.Attempts);
                Assert.True(SpinWait.SpinUntil(() => reopened.PendingCount == 0, TimeSpan.FromSeconds(1)));
                Assert.Equal(0, reopened.RejectedCount);
            }
            finally { await worker.StopAsync(CancellationToken.None); }
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task ManagedConsoleWriterSuppressesPayloadsAcrossWriteVariants()
    {
        using var destination = new StringWriter(); using var writer = new RedactingConsoleWriter(destination);
        writer.Write("PASSWORD_SECRET"); writer.WriteLine("FULL_DIALOG_SECRET");
        await writer.WriteLineAsync("BEARER_TOKEN_SECRET"); writer.Flush();
        writer.WriteLine("Audit fallback unavailable; an event was not retained. HIDDEN_SECRET");
        var output = destination.ToString();
        Assert.DoesNotContain("SECRET", output);
        Assert.Contains("[backend output redacted]", output);
        Assert.Contains("[audit fallback unavailable: event not retained]", output);
    }

    private sealed class TransientWriter : IAuditFailureWriter
    {
        public int Attempts { get; private set; }
        public TaskCompletionSource<AuditFailureEntry> Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task WriteAsync(Guid? actorId, string requestId, CancellationToken token) => throw new NotSupportedException();
        public Task WriteEventAsync(AuditFailureEntry entry, CancellationToken token)
        {
            if (++Attempts < 3) throw new InvalidOperationException("DATABASE_SECRET");
            Completed.TrySetResult(entry); return Task.CompletedTask;
        }
    }
}
