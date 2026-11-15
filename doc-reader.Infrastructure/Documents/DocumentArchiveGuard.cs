using System.IO.Compression;
using System.Xml;
using System.Runtime.InteropServices;

namespace doc_reader.Infrastructure.Documents;

// Count actual decompressed bytes before passing an OOXML package to the SDK.
internal static class DocumentArchiveGuard
{
    internal static async Task<bool> WithinLimitsAsync(ReadOnlyMemory<byte> content, int maxEntries, long maxBytes, int maxXmlDepth, CancellationToken token)
    {
        // Avoid duplicating the already size-limited document when its memory is array-backed.
        var bufferSegment = MemoryMarshal.TryGetArray(content, out ArraySegment<byte> segment)
            ? segment : new ArraySegment<byte>(content.ToArray());
        using var input = new MemoryStream(bufferSegment.Array!, bufferSegment.Offset, bufferSegment.Count, writable: false, publiclyVisible: false);
        using var archive = new ZipArchive(input, ZipArchiveMode.Read);
        if (archive.Entries.Count > maxEntries) return false;
        var buffer = new byte[8192];
        long total = 0;
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry.Length > maxBytes - total) return false;
            await using var stream = entry.Open();
            int read;
            while ((read = await stream.ReadAsync(buffer, token)) != 0)
            {
                if (read > maxBytes - total) return false;
                total += read;
            }
        }
        foreach (var entry in archive.Entries)
        {
            if (!entry.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) &&
                !entry.FullName.EndsWith(".rels", StringComparison.OrdinalIgnoreCase)) continue;
            token.ThrowIfCancellationRequested();
            using var xml = XmlReader.Create(entry.Open(), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = maxBytes,
                CloseInput = true,
                Async = true
            });
            while (await xml.ReadAsync())
            {
                token.ThrowIfCancellationRequested();
                if (xml.Depth > maxXmlDepth) return false;
            }
        }
        return true;
    }
}
