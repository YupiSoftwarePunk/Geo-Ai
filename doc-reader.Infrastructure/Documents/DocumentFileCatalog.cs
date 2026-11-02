using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Documents;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Infrastructure.Configuration;
using Microsoft.AspNetCore.DataProtection;

namespace doc_reader.Infrastructure.Documents;

public sealed class DocumentFileCatalog(BackendOptions options, IDataProtectionProvider protection) : IDocumentFileCatalog
{
    private readonly IDataProtector protector = protection.CreateProtector("doc-reader.server-document-file.v1");
    private sealed record Reference(int Version, string Root, string Path, long Length, long ModifiedTicks);

    public Task<IReadOnlyList<ServerDocumentFileResponse>> ListAsync(int offset, int limit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (offset < 0 || limit <= 0) throw new ArgumentOutOfRangeException(nameof(offset));
        try
        {
            var root = Root();
            var candidates = new List<string>();
            var enumeration = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
            foreach (var path in Directory.EnumerateFiles(root, "*", enumeration))
            {
                token.ThrowIfCancellationRequested();
                if (DocumentLoader.GetSupportedExtensions().Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
                    candidates.Add(Path.GetRelativePath(root, path).Replace('\\', '/'));
            }
            var result = new List<ServerDocumentFileResponse>();
            foreach (var relative in candidates.Order(StringComparer.Ordinal).Skip(offset).Take(limit))
            {
                token.ThrowIfCancellationRequested();
                var info = new FileInfo(DocumentContentReader.ResolvePath(root, relative));
                var reference = new Reference(1, RootIdentity(root), relative, info.Length, info.LastWriteTimeUtc.Ticks);
                var id = protector.Protect(JsonSerializer.Serialize(reference));
                result.Add(new(id, info.Name, info.Length, new DateTimeOffset(info.LastWriteTimeUtc)));
            }
            return Task.FromResult<IReadOnlyList<ServerDocumentFileResponse>>(result);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException or ResourceAccessDeniedException or CryptographicException)
        { throw new DocumentFileUnavailableException(); }
    }

    public Task<DocumentFileSelection> ResolveAsync(string sourceFileId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Reference reference;
        try
        {
            reference = JsonSerializer.Deserialize<Reference>(protector.Unprotect(sourceFileId)) ?? throw new InvalidDocumentFileReferenceException();
        }
        catch (Exception error) when (error is CryptographicException or ArgumentException or FormatException or JsonException)
        { throw new InvalidDocumentFileReferenceException(); }
        try
        {
            var root = Root();
            if (reference.Version != 1 || reference.Root != RootIdentity(root)) throw new InvalidDocumentFileReferenceException();
            var info = new FileInfo(DocumentContentReader.ResolvePath(root, reference.Path));
            if (info.Length != reference.Length || info.LastWriteTimeUtc.Ticks != reference.ModifiedTicks) throw new DocumentFileChangedException();
            token.ThrowIfCancellationRequested();
            return Task.FromResult(new DocumentFileSelection(reference.Path, info.Length, info.LastWriteTimeUtc));
        }
        catch (ResourceAccessDeniedException) { throw new InvalidDocumentFileReferenceException(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { throw new DocumentFileUnavailableException(); }
    }

    private string Root()
    {
        var root = Path.GetFullPath(options.Storage.DocumentRoot);
        var attributes = File.GetAttributes(root);
        if (!attributes.HasFlag(FileAttributes.Directory) || attributes.HasFlag(FileAttributes.ReparsePoint)) throw new DocumentFileUnavailableException();
        return Path.TrimEndingDirectorySeparator(root);
    }

    private static string RootIdentity(string root) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
        OperatingSystem.IsWindows() ? root.ToUpperInvariant() : root)));
}
