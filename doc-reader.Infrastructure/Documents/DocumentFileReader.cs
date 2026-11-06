using System.Security.Cryptography;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Infrastructure.Configuration;

namespace doc_reader.Infrastructure.Documents;

public sealed class DocumentFileReader(BackendOptions options, IRuntimeSettings? settings = null) : IDocumentFileReader
{
    public async Task<DocumentFileSnapshot?> ReadAsync(string relativePath, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var path = DocumentContentReader.ResolvePath(options.Storage.DocumentRoot, relativePath);
            // Snapshot bytes without text extraction; only the registered content hash may be delivered.
            var bytes = await DocumentFileBytes.ReadAsync(path, settings, token, () => DocumentContentReader.ResolvePath(options.Storage.DocumentRoot, relativePath));
            DocumentContentReader.ResolvePath(options.Storage.DocumentRoot, relativePath);
            return new(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)), Path.GetFileName(path));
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
