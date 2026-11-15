using System.Security.Cryptography;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Infrastructure.Configuration;

namespace doc_reader.Infrastructure.Documents;

public sealed class DocumentFileReader(BackendOptions options, IRuntimeSettings? settings = null) : IDocumentFileReader
{
    public Task<DocumentFileSnapshot?> ReadAsync(string relativePath, CancellationToken token) =>
        ReadSourceAsync(relativePath, async (path, verifyPath) =>
        {
            var bytes = await DocumentFileBytes.ReadAsync(path, settings, token, verifyPath);
            return new DocumentFileSnapshot(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)), Path.GetFileName(path));
        }, token);

    public Task<string?> ReadHashAsync(string relativePath, CancellationToken token) =>
        ReadSourceAsync(relativePath, (path, verifyPath) => DocumentFileBytes.ReadHashAsync(path, settings, token, verifyPath), token);

    private async Task<T?> ReadSourceAsync<T>(string relativePath, Func<string, Action, Task<T>> read, CancellationToken token) where T : class
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var path = DocumentContentReader.ResolvePath(options.Storage.DocumentRoot, relativePath);
            void VerifyPath() => DocumentContentReader.ResolvePath(options.Storage.DocumentRoot, relativePath);
            var result = await read(path, VerifyPath);
            VerifyPath();
            return result;
        }
        catch (FileNotFoundException) when (Directory.Exists(options.Storage.DocumentRoot)) { return null; }
        catch (DirectoryNotFoundException) when (Directory.Exists(options.Storage.DocumentRoot)) { return null; }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Never propagate a storage path or operating-system exception to the HTTP boundary.
            throw new DocumentFileUnavailableException();
        }
    }
}
