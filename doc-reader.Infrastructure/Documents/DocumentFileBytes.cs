using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
namespace doc_reader.Infrastructure.Documents;

internal static class DocumentFileBytes
{
    internal static async Task<byte[]> ReadAsync(string path, IRuntimeSettings? settings, CancellationToken token)
    {
        var limit = settings is null ? null : (await settings.ReadAsync(token)).MaxFileSizeBytes;
        if (limit is null) return await File.ReadAllBytesAsync(path, token);
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        if (file.Length > limit.Value) throw new DocumentTooLargeException();
        using var output = new MemoryStream(); var buffer = new byte[81920];
        int read;
        while ((read = await file.ReadAsync(buffer, token)) > 0)
        {
            if (output.Length > limit.Value - read) throw new DocumentTooLargeException();
            await output.WriteAsync(buffer.AsMemory(0, read), token);
        }
        return output.ToArray();
    }
}
