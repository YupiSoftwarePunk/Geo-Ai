using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using doc_reader.Application.Exceptions;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Documents;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace doc_reader.Tests;

public sealed class DocumentFileCatalogTests
{
    [Fact]
    public async Task CatalogListsOnlySupportedFilesWithOpaqueReferencesAndStablePageOrder()
    {
        using var fixture = new Files();
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "a.txt"), "PRIVATE_BODY");
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "b.exe"), "not supported");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "PRIVATE_FOLDER"));
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "PRIVATE_FOLDER", "c.MD"), "PRIVATE_BODY");
        var first = Assert.Single(await fixture.Catalog().ListAsync(0, 1, default));
        var second = Assert.Single(await fixture.Catalog().ListAsync(1, 1, default));
        Assert.Equal("c.MD", first.FileName); Assert.Equal("a.txt", second.FileName); // Ordinal order of internal relative names.
        Assert.Empty(await fixture.Catalog().ListAsync(2, 1, default));
        var json = JsonSerializer.Serialize(new[] { first, second });
        Assert.DoesNotContain("PRIVATE_BODY", json); Assert.DoesNotContain("PRIVATE_FOLDER", json); Assert.DoesNotContain(fixture.Root, json);
        Assert.False(Guid.TryParse(first.SourceFileId, out _));
        var selected = await fixture.Catalog().ResolveAsync(first.SourceFileId, default);
        Assert.Equal("PRIVATE_FOLDER/c.MD", selected.RelativePath); Assert.Equal(first.SizeBytes, selected.SizeBytes);
    }

    [Fact]
    public async Task MetadataDoesNotRequireOpeningFileContents()
    {
        using var fixture = new Files(); var path = Path.Combine(fixture.Root, "locked.txt");
        await File.WriteAllTextAsync(path, "PRIVATE_BODY");
        using var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal("locked.txt", Assert.Single(await fixture.Catalog().ListAsync(0, 5, default)).FileName);
    }

    [Fact]
    public async Task PersistentKeysAllowReferenceResolutionAfterProviderRecreation()
    {
        using var fixture = new Files(); await File.WriteAllTextAsync(Path.Combine(fixture.Root, "file.txt"), "text");
        var id = Assert.Single(await fixture.Catalog().ListAsync(0, 2, default)).SourceFileId;
        Assert.Equal("file.txt", (await fixture.Catalog().ResolveAsync(id, default)).RelativePath);
        var otherRoot = Path.Combine(fixture.Directory, "other"); Directory.CreateDirectory(otherRoot);
        await File.WriteAllTextAsync(Path.Combine(otherRoot, "file.txt"), "text");
        await Assert.ThrowsAsync<InvalidDocumentFileReferenceException>(() => fixture.Catalog(otherRoot).ResolveAsync(id, default));
    }

    [Theory]
    [InlineData("../private.txt")]
    [InlineData("C:/private.txt")]
    [InlineData("not-a-server-file-reference")]
    [InlineData("")]
    public async Task RawPathsAndUnknownReferencesAreRejectedWithoutEchoingInput(string value)
    {
        using var fixture = new Files();
        var error = await Assert.ThrowsAsync<InvalidDocumentFileReferenceException>(() => fixture.Catalog().ResolveAsync(value, default));
        Assert.Null(error.InnerException); Assert.DoesNotContain(fixture.Root, error.ToString());
    }

    [Fact]
    public async Task TamperingAndFileReplacementInvalidateASelection()
    {
        using var fixture = new Files(); var path = Path.Combine(fixture.Root, "file.txt"); await File.WriteAllTextAsync(path, "first");
        var id = Assert.Single(await fixture.Catalog().ListAsync(0, 1, default)).SourceFileId;
        var changed = id[..(id.Length / 2)] + (id[id.Length / 2] == 'A' ? 'B' : 'A') + id[(id.Length / 2 + 1)..];
        await Assert.ThrowsAsync<InvalidDocumentFileReferenceException>(() => fixture.Catalog().ResolveAsync(changed, default));
        await File.WriteAllTextAsync(path, "new longer content");
        await Assert.ThrowsAsync<DocumentFileChangedException>(() => fixture.Catalog().ResolveAsync(id, default));
        File.Delete(path);
        var unavailable = await Assert.ThrowsAsync<DocumentFileUnavailableException>(() => fixture.Catalog().ResolveAsync(id, default));
        Assert.Null(unavailable.InnerException); Assert.DoesNotContain(fixture.Root, unavailable.ToString());
    }

    [Fact]
    public async Task ValidlyProtectedTraversalIsStillRejectedAndLinksAreNotEnumerated()
    {
        using var fixture = new Files(); var outside = Path.Combine(fixture.Directory, "outside"); Directory.CreateDirectory(outside);
        await File.WriteAllTextAsync(Path.Combine(outside, "private.txt"), "PRIVATE_OUTSIDE");
        var link = Path.Combine(fixture.Root, "link");
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var start = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (var argument in new[] { "/c", "mklink", "/J", link, outside }) start.ArgumentList.Add(argument);
                using var process = Process.Start(start)!; await process.WaitForExitAsync(); Assert.Equal(0, process.ExitCode);
            }
            else System.IO.Directory.CreateSymbolicLink(link, outside);
            Assert.Empty(await fixture.Catalog().ListAsync(0, 10, default));
            var rootIdentity = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(OperatingSystem.IsWindows() ? fixture.Root.ToUpperInvariant() : fixture.Root)));
            foreach (var path in new[] { "../outside/private.txt", "link/private.txt" })
            {
                var payload = JsonSerializer.Serialize(new { Version = 1, Root = rootIdentity, Path = path, Length = 15L, ModifiedTicks = 0L });
                var reference = fixture.Protection().CreateProtector("doc-reader.server-document-file.v1").Protect(payload);
                await Assert.ThrowsAsync<InvalidDocumentFileReferenceException>(() => fixture.Catalog().ResolveAsync(reference, default));
            }
        }
        finally { if (System.IO.Directory.Exists(link)) System.IO.Directory.Delete(link); }
    }

    [Fact]
    public async Task MissingStorageAndCanceledRequestsFailSafely()
    {
        using var fixture = new Files();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Catalog().ListAsync(0, 1, new(true)));
        System.IO.Directory.Delete(fixture.Root);
        var error = await Assert.ThrowsAsync<DocumentFileUnavailableException>(() => fixture.Catalog().ListAsync(0, 1, default));
        Assert.DoesNotContain(fixture.Root, error.ToString()); Assert.Null(error.InnerException);
    }

    internal sealed class Files : IDisposable
    {
        internal string Directory { get; } = Path.Combine(Path.GetTempPath(), "geo-ai-server-files-" + Guid.NewGuid().ToString("N"));
        internal string Root => Path.Combine(Directory, "documents");
        internal Files() { System.IO.Directory.CreateDirectory(Root); }
        internal IDataProtectionProvider Protection() => DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(Directory, "keys")),
            builder => builder.SetApplicationName("file-catalog-tests"));
        internal DocumentFileCatalog Catalog(string? root = null) => new(BackendOptions.Read(new ConfigurationBuilder().Build(), Directory) with
        { Storage = new(root ?? Root, Path.Combine(Directory, "keys")) }, Protection());
        public void Dispose()
        {
            var resolved = Path.GetFullPath(Directory);
            if (!resolved.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(resolved).StartsWith("geo-ai-server-files-", StringComparison.Ordinal)) throw new InvalidOperationException("Unexpected test directory.");
            System.IO.Directory.Delete(resolved, recursive: true);
        }
    }
}
