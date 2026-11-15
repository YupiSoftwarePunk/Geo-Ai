using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Administration;
using doc_reader.Application.Exceptions;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Documents;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace doc_reader.Tests;

public sealed class DocumentStorageDiagnosticsTests
{
    private static DocumentContentReader Reader(string root, IRuntimeSettings? settings = null) => new(
        BackendOptions.Read(new ConfigurationBuilder().Build(), Path.GetFullPath(root)) with { Storage = new(root, root) }, settings ?? TestDocumentLimits.Settings);

    [Fact]
    public async Task MissingRootAndMissingFileHaveSafeUnavailableErrors()
    {
        var root = Path.Combine(Path.GetTempPath(), "geo-ai-unavailable-" + Guid.NewGuid().ToString("N"));
        var error = await Assert.ThrowsAsync<DocumentFileUnavailableException>(() => Reader(root).ReadAsync("file.txt", default));
        Assert.DoesNotContain(root, error.ToString());
        var directory = Directory.CreateTempSubdirectory("geo-ai-storage-");
        try
        {
            error = await Assert.ThrowsAsync<DocumentFileUnavailableException>(() => Reader(directory.FullName).ReadAsync("missing.txt", default));
            Assert.DoesNotContain(directory.FullName, error.ToString());
        }
        finally { directory.Delete(true); }
    }

    [Theory]
    [InlineData("file.exe")]
    [InlineData("../outside.txt")]
    public async Task UnsupportedFormatsAndTraversalRemainDeniedBeforeStorageAccess(string path) =>
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => Reader("unused").ReadAsync(path, default));

    [Fact]
    public async Task SizeLimitAndMetadataAreBasedOnActualUtf8Bytes()
    {
        var directory = Directory.CreateTempSubdirectory("geo-ai-storage-");
        try
        {
            var path = Path.Combine(directory.FullName, "sample.txt");
            await File.WriteAllBytesAsync(path, System.Text.Encoding.UTF8.GetBytes("Керн"));
            var snapshot = await Reader(directory.FullName, new Settings(8)).ReadAsync("sample.txt", default);
            Assert.Equal(8, snapshot.SizeBytes);
            Assert.Equal("sample.txt", snapshot.FileName);
            Assert.Equal("text/plain", snapshot.MediaType);
            Assert.Equal(File.GetLastWriteTimeUtc(path), snapshot.ModifiedAtUtc);
            Assert.Equal(64, snapshot.ContentHash.Length);
            await Assert.ThrowsAsync<DocumentTooLargeException>(() => Reader(directory.FullName, new Settings(7)).ReadAsync("sample.txt", default));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task MissingLimitFailsClosedBeforeReadingSource()
    {
        var directory = Directory.CreateTempSubdirectory("geo-ai-no-limit-");
        try
        {
            var path = Path.Combine(directory.FullName, "sample.txt");
            await File.WriteAllTextAsync(path, "test content");
            var options = BackendOptions.Read(new ConfigurationBuilder().Build(), directory.FullName) with { Storage = new(directory.FullName, directory.FullName) };
            await Assert.ThrowsAsync<FeatureNotConfiguredException>(() => new DocumentContentReader(options).ReadAsync("sample.txt", default));
            await Assert.ThrowsAsync<FeatureNotConfiguredException>(() => new DocumentFileReader(options).ReadAsync("sample.txt", default));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task CancellationIsNotConvertedToUnavailableStorage()
    {
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Reader("missing").ReadAsync("file.txt", cancellation.Token));
    }

    private sealed class Settings(long limit) : IRuntimeSettings
    {
        public Task<SystemSettingsResponse> ReadAsync(CancellationToken token) => Task.FromResult(new SystemSettingsResponse(limit, null, null));
    }
}
