using System.Diagnostics;
using System.Security.Cryptography;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Documents;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace doc_reader.Tests;

public sealed class DocumentDownloadTests
{
    [Fact]
    public async Task UnassignedIdNeverReachesTheFilesystem()
    {
        var files = new Files();
        Assert.Null(await new DocumentDownloadService(new EmptyDocumentCatalogStore(), files).DownloadAsync(Guid.NewGuid(), Guid.NewGuid(), default));
        Assert.Equal(0, files.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChangedBytesAndAccessRevokedDuringReadingAreNeverReturned(bool revoke)
    {
        var store = new Store();
        var files = new Files { Snapshot = new([1, 2], revoke ? store.Row.ContentHash : "different", "file.txt"), AfterRead = () => store.Revoked = revoke };
        Assert.Null(await new DocumentDownloadService(store, files).DownloadAsync(Guid.NewGuid(), store.Row.Id, default));
        Assert.Equal(1, files.Calls);
        Assert.Equal(revoke ? 2 : 1, store.Validations);
    }

    [Fact]
    public async Task MatchingSnapshotIsRevalidatedAndCancellationIsNotHidden()
    {
        var store = new Store();
        var snapshot = new DocumentFileSnapshot([0, 255, 3], store.Row.ContentHash, "file.pdf");
        var files = new Files { Snapshot = snapshot };
        Assert.Same(snapshot, await new DocumentDownloadService(store, files).DownloadAsync(Guid.NewGuid(), store.Row.Id, default));
        Assert.Equal(2, store.Validations);
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        files.Error = new OperationCanceledException(cancellation.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new DocumentDownloadService(store, files).DownloadAsync(Guid.NewGuid(), store.Row.Id, cancellation.Token));
    }

    [Fact]
    public async Task CitationVersionIsCheckedBeforeAndAfterFileReadIncludingLegacyNullKey()
    {
        var store = new Store();
        var files = new Files { Snapshot = new([1, 2], store.Row.ContentHash, "file.pdf"), AfterRead = () => store.Row.ExtractionKey = "changed" };
        var service = new DocumentDownloadService(store, files);
        Assert.Null(await service.DownloadAsync(Guid.NewGuid(), store.Row.Id, default, new("other", null)));
        Assert.Equal(0, files.Calls);
        Assert.Null(await service.DownloadAsync(Guid.NewGuid(), store.Row.Id, default, new(store.Row.ContentHash, null)));
        Assert.Equal(1, files.Calls);
        Assert.Equal(2, store.Validations);
    }

    [Fact]
    public async Task ReaderReturnsOriginalBinaryBytesAndMissingFilesWithoutExtraction()
    {
        var root = Path.Combine(Path.GetTempPath(), "geo-ai-download-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            byte[] bytes = [0, 255, 12, 0, 1]; // Intentionally not a parseable PDF; downloading must not invoke extraction.
            await File.WriteAllBytesAsync(Path.Combine(root, "raw.pdf"), bytes);
            var reader = Reader(root);
            var snapshot = await reader.ReadAsync("raw.pdf", default);
            Assert.Equal(bytes, snapshot!.Content);
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), snapshot.ContentHash);
            Assert.Equal("raw.pdf", snapshot.FileName);
            Assert.Null(await reader.ReadAsync("missing.txt", default));
            Assert.Null(await reader.ReadAsync("missing/folder.txt", default));
            using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.ReadAsync("raw.pdf", cancellation.Token));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData(".. /outside.txt")]
    [InlineData("folder./outside.txt")]
    [InlineData("folder /outside.txt")]
    [InlineData("/outside.txt")]
    [InlineData("C:/outside.txt")]
    [InlineData("folder\\outside.txt")]
    [InlineData("folder/../outside.txt")]
    [InlineData(".env")]
    public async Task ReaderRejectsTraversalBeforeOpeningAFile(string path) =>
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => Reader("unused-root").ReadAsync(path, default));

    [Fact]
    public async Task MissingStorageRootHasSafeUnavailableDiagnostic()
    {
        var root = Path.Combine(Path.GetTempPath(), "geo-ai-missing-" + Guid.NewGuid().ToString("N"));
        var error = await Assert.ThrowsAsync<DocumentFileUnavailableException>(() => Reader(root).ReadAsync("file.txt", default));
        Assert.DoesNotContain(root, error.Message);
        Assert.Null(error.InnerException);
    }

    [Fact]
    public async Task ReaderRejectsDirectoryLinksOutsideTheStorageRoot()
    {
        var temporary = Path.Combine(Path.GetTempPath(), "geo-ai-download-link-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(temporary, "root");
        var outside = Path.Combine(temporary, "outside");
        var link = Path.Combine(root, "link");
        Directory.CreateDirectory(root); Directory.CreateDirectory(outside);
        await File.WriteAllTextAsync(Path.Combine(outside, "private.txt"), "PRIVATE_OUTSIDE");
        try
        {
            if (OperatingSystem.IsWindows())
            {
                // NTFS junctions need no symlink privilege. Generated temporary paths are the only arguments.
                var start = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (var argument in new[] { "/c", "mklink", "/J", link, outside }) start.ArgumentList.Add(argument);
                using var process = Process.Start(start)!;
                await process.WaitForExitAsync();
                Assert.Equal(0, process.ExitCode);
            }
            else Directory.CreateSymbolicLink(link, outside);
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => Reader(root).ReadAsync("link/private.txt", default));
        }
        finally
        {
            // Remove the link itself before recursively cleaning the directory created by this test.
            if (Directory.Exists(link)) Directory.Delete(link);
            Directory.Delete(temporary, recursive: true);
        }
    }

    private static DocumentFileReader Reader(string root) => new(BackendOptions.Read(new ConfigurationBuilder().Build(), Path.GetTempPath()) with
    { Storage = new StorageOptions(root, Path.Combine(root, "keys")) }, TestDocumentLimits.Settings);

    private sealed class Store : EmptyDocumentCatalogStore
    {
        internal Document Row { get; } = new() { RelativePath = "file.txt", ContentHash = "hash" };
        internal bool Revoked { get; set; }
        internal int Validations { get; private set; }
        public override Task<DocumentCatalogEntry?> FindReadableAsync(Guid userId, Guid documentId, CancellationToken token) => Task.FromResult<DocumentCatalogEntry?>(new(Row, null));
        public override Task ValidateAsync(Guid userId, IReadOnlyList<SourceDocument> documents, CancellationToken token)
        {
            Validations++;
            Assert.All(documents, document => { Assert.Equal(userId, document.RequestedByUserId); Assert.Equal(Row.AccessVersion, document.AccessVersion); });
            return Revoked || documents.Any(document => document.RequireExtractionKey && document.ExtractionKey != Row.ExtractionKey)
                ? throw new ResourceAccessDeniedException() : Task.CompletedTask;
        }
    }

    private sealed class Files : IDocumentFileReader
    {
        internal int Calls { get; private set; }
        internal DocumentFileSnapshot? Snapshot { get; init; }
        internal Action? AfterRead { get; init; }
        internal Exception? Error { get; set; }
        public Task<DocumentFileSnapshot?> ReadAsync(string relativePath, CancellationToken token)
        {
            Calls++; AfterRead?.Invoke();
            return Error is null ? Task.FromResult(Snapshot) : Task.FromException<DocumentFileSnapshot?>(Error);
        }
    }
}
