using System.Security.Cryptography;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
namespace doc_reader.Infrastructure.Documents;

internal static class DocumentFileBytes
{
    internal static async Task<byte[]> ReadAsync(string path, IRuntimeSettings? settings, CancellationToken token, Action? validatePath = null)
    {
        using var output = new MemoryStream();
        await ReadBoundedAsync(path, settings, output.WriteAsync, token, validatePath);
        return output.ToArray();
    }

    internal static async Task<string> ReadHashAsync(string path, IRuntimeSettings? settings, CancellationToken token, Action validatePath)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await ReadBoundedAsync(path, settings, (bytes, _) =>
        {
            hash.AppendData(bytes.Span);
            return ValueTask.CompletedTask;
        }, token, validatePath);
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static async Task ReadBoundedAsync(string path, IRuntimeSettings? settings,
        Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask> consume, CancellationToken token, Action? validatePath)
    {
        var limit = settings is null ? null : (await settings.ReadAsync(token)).MaxFileSizeBytes;
        validatePath?.Invoke();
        if (limit is null or <= 0) throw new FeatureNotConfiguredException();
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        if (file.Length > limit.Value) throw new DocumentTooLargeException();
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await file.ReadAsync(buffer, token)) > 0)
        {
            if (total > limit.Value - read) throw new DocumentTooLargeException();
            total += read;
            await consume(buffer.AsMemory(0, read), token);
        }
        validatePath?.Invoke();
    }
}
