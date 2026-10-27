using System.Security.Cryptography;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Infrastructure.Configuration;

namespace doc_reader.Infrastructure.Documents;

public sealed class DocumentContentReader(BackendOptions options) : IDocumentContentReader
{
    public async Task<(string Text, string ContentHash)> ReadAsync(string relativePath, CancellationToken token)
    {
        var path = ResolvePath(options.Storage.DocumentRoot, relativePath);
        try
        {
            // Extraction and hashing consume the same immutable byte snapshot.
            var bytes = await File.ReadAllBytesAsync(path, token);
            var text = DocumentLoader.ExtractSnapshot(bytes, Path.GetExtension(path), token);
            return (text, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        }
        catch (Exception exception) when (exception is not OperationCanceledException && exception is not ResourceAccessDeniedException)
        {
            throw new InvalidOperationException("The registered document could not be read. Check the document storage and format.");
        }
    }

    internal static string ResolvePath(string root, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath) || relativePath.Contains('\\') ||
            relativePath.Contains(':') || relativePath.Split('/').Any(part => part is "" or "." or "..") ||
            !DocumentLoader.GetSupportedExtensions().Contains(Path.GetExtension(relativePath), StringComparer.OrdinalIgnoreCase))
            throw new ResourceAccessDeniedException();
        var directory = Path.GetFullPath(root);
        var current = directory;
        // Reject symlinks/junctions at every component rather than following them outside the root.
        if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw new ResourceAccessDeniedException();
        foreach (var part in relativePath.Split('/'))
        {
            current = Path.Combine(current, part);
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw new ResourceAccessDeniedException();
        }
        var path = Path.GetFullPath(current);
        if (!path.StartsWith(directory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new ResourceAccessDeniedException();
        return path;
    }
}
