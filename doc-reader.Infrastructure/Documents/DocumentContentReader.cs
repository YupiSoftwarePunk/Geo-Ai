using System.Security.Cryptography;
using System.Text;
using doc_reader.Application.Models;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Infrastructure.Configuration;

namespace doc_reader.Infrastructure.Documents;

public sealed class DocumentContentReader(BackendOptions options, IRuntimeSettings? settings = null) : IDocumentContentReader
{
    public async Task<DocumentContentSnapshot> ReadAsync(string relativePath, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var path = ResolvePath(options.Storage.DocumentRoot, relativePath);
            // Extraction and hashing consume the same immutable byte snapshot.
            var modified = File.GetLastWriteTimeUtc(path);
            var bytes = await DocumentFileBytes.ReadAsync(path, settings, token, () => DocumentContentReader.ResolvePath(options.Storage.DocumentRoot, relativePath));
            if (modified != File.GetLastWriteTimeUtc(path)) throw new InvalidOperationException("The document changed during reading.");
            var extension = Path.GetExtension(path).ToLowerInvariant();
            var sections = DocumentLoader.ExtractSections(bytes, extension, token);
            var text = string.Join(Environment.NewLine, sections.Select(section => section.Text));
            var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
            var extractionKey = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
                hash + "\0catalog-fragments-v1\0" + options.Rag.ChunkSize + "\0" + options.Rag.Overlap + "\0" + text)));
            var fragments = sections.SelectMany(section => DocumentTextSplitter.Split(section.Text, options.Rag.ChunkSize, options.Rag.Overlap)
                .Select(chunk => new DocumentFragmentSnapshot(chunk, section.Page, section.Section))).ToArray();
            return new(text, hash, Path.GetFileName(path), MediaType(extension), bytes.LongLength, modified, extractionKey, fragments);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            throw new DocumentFileUnavailableException();
        }
        catch (Exception exception) when (exception is not OperationCanceledException && exception is not ResourceAccessDeniedException && exception is not DocumentTooLargeException)
        {
            throw new InvalidOperationException("The registered document could not be read. Check the document storage and format.");
        }
    }

    private static string MediaType(string extension) => extension switch
    {
        ".pdf" => "application/pdf",
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        ".md" => "text/markdown",
        ".csv" => "text/csv",
        ".tsv" => "text/tab-separated-values",
        ".rtf" => "application/rtf",
        ".json" => "application/json",
        ".xml" => "application/xml",
        ".html" or ".htm" => "text/html",
        _ => "text/plain"
    };

    internal static string ResolvePath(string root, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath) || relativePath.Contains('\\') ||
            relativePath.Contains(':') || relativePath.Split('/').Any(part => part is "" or "." or ".." || part.EndsWith('.') || part.EndsWith(' ') || part.Any(char.IsControl)) ||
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
