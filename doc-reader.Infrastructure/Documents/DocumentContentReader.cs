using System.Security.Cryptography;
using System.Text;
using doc_reader.Application.Models;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Domain.Entities;
using System.Text.Json;

namespace doc_reader.Infrastructure.Documents;

public sealed class DocumentContentReader(BackendOptions options, IRuntimeSettings? settings = null, IDocumentTextExtractor? extractor = null) : IDocumentContentReader
{
    public Task<DocumentContentSnapshot> ReadAsync(string relativePath, CancellationToken token) => ReadCoreAsync(relativePath, null, token);

    public Task<DocumentContentSnapshot> ReadAsync(string relativePath, Func<CancellationToken, Task> beforeChunking, CancellationToken token) =>
        ReadCoreAsync(relativePath, beforeChunking, token);

    private async Task<DocumentContentSnapshot> ReadCoreAsync(string relativePath, Func<CancellationToken, Task>? beforeChunking, CancellationToken token)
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
            var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
            var source = new ExtractionSource(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(relativePath))),
                Path.GetFileName(path), MediaType(extension), hash);
            using var fallback = extractor is null ? new DocumentTextExtractor(options.Extraction) : null;
            var extraction = await (extractor ?? fallback!).ExtractAsync(source, bytes, token);
            if (extraction.Outcome == ExtractionOutcome.Empty && extraction.Warnings.Any(warning => warning.Code == ExtractionWarningCode.PossibleOcrRequired))
                throw new DocumentOcrRequiredException();
            if (!extraction.CanIndex && extraction.Outcome != ExtractionOutcome.Empty) throw new DocumentExtractionException(extraction);
            var text = string.Join("\n", extraction.Segments.Select(segment => segment.Text));
            string? spreadsheetData = null;
            if (extraction.Spreadsheet is not null)
            {
                try
                {
                    using var output = new SpreadsheetSnapshotBuffer(options.Extraction.MaxSpreadsheetSnapshotBytes);
                    await JsonSerializer.SerializeAsync(output, extraction.Spreadsheet, cancellationToken: token);
                    spreadsheetData = Encoding.UTF8.GetString(output.GetBuffer(), 0, checked((int)output.Length));
                }
                catch (ExtractionLimitExceededException) { throw LimitExceeded(); }
            }
            var extractionKey = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
                hash + "\0catalog-fragments-v2\0" + extraction.ExtractorVersion + "\0" + options.Rag.ChunkSize.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                "\0" + options.Rag.Overlap.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\0" +
                JsonSerializer.Serialize(extraction.Segments) + (spreadsheetData is null ? "" : "\0" + spreadsheetData))));
            if (beforeChunking is not null) await beforeChunking(token);
            var fragments = new List<DocumentFragmentSnapshot>();
            foreach (var segment in extraction.Segments)
            {
                token.ThrowIfCancellationRequested();
                var table = segment.Table;
                var origin = new DocumentFragmentOrigin(segment.Ordinal, segment.Kind.ToString(), segment.SectionPath.ToArray(), segment.HeadingLevel,
                    table is null ? null : new(table.TableId, table.Sheet, table.StartRow, table.EndRow, table.StartColumn, table.EndColumn));
                var section = segment.SectionPath.Count == 0 ? null : string.Join(" / ", segment.SectionPath);
                foreach (var chunk in DocumentTextSplitter.Enumerate(segment.Text, options.Rag.ChunkSize, options.Rag.Overlap, token,
                    preserveEdgeTabs: segment.Kind == ExtractionSegmentKind.Table))
                {
                    if (options.Extraction.MaxFragments is int maxFragments && fragments.Count >= maxFragments)
                        throw LimitExceeded();
                    fragments.Add(new(chunk, segment.Page, section, origin));
                }
            }
            var metadata = new DocumentExtractionMetadata(extraction.ExtractorVersion, extraction.Outcome.ToString(),
                extraction.Warnings.Select(warning => new DocumentExtractionDiagnostic(warning.Code.ToString(), warning.SegmentOrdinal, warning.Page)).ToArray(),
                extraction.Errors.Select(error => new DocumentExtractionDiagnostic(error.Code.ToString(), error.SegmentOrdinal)).ToArray());
            return new(text, hash, source.FileName, source.MediaType, bytes.LongLength, modified, extractionKey, fragments, metadata, spreadsheetData) { OriginalBytes = bytes };

            DocumentExtractionException LimitExceeded() => new(new(source, extraction.ExtractorVersion, [],
                errors: [new(ExtractionErrorCode.LimitExceeded)]));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            throw new DocumentFileUnavailableException();
        }
        catch (Exception exception) when (exception is not OperationCanceledException && exception is not ResourceAccessDeniedException && exception is not DocumentFileChangedException && exception is not DocumentTooLargeException && exception is not FeatureNotConfiguredException && exception is not DocumentExtractionException && exception is not DocumentOcrRequiredException)
        {
            throw new InvalidOperationException("The registered document could not be read. Check the document storage and format.");
        }
    }

    private sealed class SpreadsheetSnapshotBuffer(int? maxBytes) : MemoryStream
    {
        private void Check(int count)
        {
            if (maxBytes.HasValue && count > maxBytes.Value - Length) throw new ExtractionLimitExceededException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            Check(count);
            base.Write(buffer, offset, count);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Check(buffer.Length);
            return base.WriteAsync(buffer, cancellationToken);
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
