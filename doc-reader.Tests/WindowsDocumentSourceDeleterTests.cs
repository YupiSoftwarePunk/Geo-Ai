using System.Security.Cryptography;
using doc_reader.Application.Exceptions;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Documents;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace doc_reader.Tests;

public sealed class WindowsDocumentSourceDeleterTests
{
    [Fact]
    public async Task DeletesOnlyWhenTheOpenedFileMatchesTheExpectedHash()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Path.Combine(Path.GetTempPath(), "geo-ai-delete-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "document.txt");
            var original = System.Text.Encoding.UTF8.GetBytes("original");
            await File.WriteAllBytesAsync(path, original);
            var options = BackendOptions.Read(new ConfigurationBuilder().Build(), Path.GetTempPath()) with { Storage = new StorageOptions(root, Path.Combine(root, "keys")) };
            var deleter = new WindowsDocumentSourceDeleter(options);
            await Assert.ThrowsAsync<DocumentFileChangedException>(() => deleter.DeleteIfUnchangedAsync("document.txt", new string('0', 64), default));
            Assert.Equal(original, await File.ReadAllBytesAsync(path));
            await deleter.DeleteIfUnchangedAsync("document.txt", Convert.ToHexStringLower(SHA256.HashData(original)), default);
            Assert.False(File.Exists(path));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task UnsupportedPlatformsFailClosed()
    {
        if (OperatingSystem.IsWindows()) return;
        var options = BackendOptions.Read(new ConfigurationBuilder().Build(), Path.GetTempPath());
        await Assert.ThrowsAsync<DocumentFileUnavailableException>(() => new WindowsDocumentSourceDeleter(options).DeleteIfUnchangedAsync("document.txt", new string('0', 64), default));
    }
}
