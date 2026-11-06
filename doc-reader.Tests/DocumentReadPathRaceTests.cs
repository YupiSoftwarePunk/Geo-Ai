using System.Diagnostics;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Administration;
using doc_reader.Application.Exceptions;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Documents;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace doc_reader.Tests;

public sealed class DocumentReadPathRaceTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task DirectoryReplacedByLinkDuringSettingsReadNeverReturnsOutsideBytes(bool contentReader, bool limited)
    {
        var directory = Directory.CreateTempSubdirectory("geo-ai-path-race-");
        var root = Path.Combine(directory.FullName, "root");
        var folder = Path.Combine(root, "folder");
        var previous = Path.Combine(root, "previous");
        var outside = Path.Combine(directory.FullName, "outside");
        Directory.CreateDirectory(folder); Directory.CreateDirectory(outside);
        await File.WriteAllTextAsync(Path.Combine(folder, "source.txt"), "AUTHORIZED_INSIDE");
        await File.WriteAllTextAsync(Path.Combine(outside, "source.txt"), "PRIVATE_OUTSIDE");
        var linked = false;
        try
        {
            var settings = new Settings(async () =>
            {
                Directory.Move(folder, previous);
                if (OperatingSystem.IsWindows())
                {
                    var start = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                    foreach (var arg in new[] { "/c", "mklink", "/J", folder, outside }) start.ArgumentList.Add(arg);
                    using var process = Process.Start(start)!;
                    await process.WaitForExitAsync();
                    Assert.Equal(0, process.ExitCode);
                }
                else Directory.CreateSymbolicLink(folder, outside);
                linked = true;
            }, limited);
            var options = BackendOptions.Read(new ConfigurationBuilder().Build(), root) with { Storage = new(root, root) };
            if (contentReader)
                await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => new DocumentContentReader(options, settings).ReadAsync("folder/source.txt", default));
            else
                await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => new DocumentFileReader(options, settings).ReadAsync("folder/source.txt", default));
        }
        finally
        {
            if (linked) Directory.Delete(folder); // Remove only the junction before cleaning the owned temporary directory.
            directory.Delete(true);
        }
    }

    private sealed class Settings(Func<Task> replace, bool limited) : IRuntimeSettings
    {
        public async Task<SystemSettingsResponse> ReadAsync(CancellationToken token)
        {
            await replace();
            return new(limited ? 1024 : null, null, null);
        }
    }
}
