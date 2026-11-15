using System.IO.Compression;
using System.Xml;
using System.Runtime.InteropServices;

namespace doc_reader.Infrastructure.Documents;

// Count actual decompressed bytes before passing an OOXML package to the SDK.
internal static class DocumentArchiveGuard
{
    internal static async Task<bool> WithinLimitsAsync(ReadOnlyMemory<byte> content, int maxEntries, long maxBytes, int maxXmlDepth,
        CancellationToken token, int? maxPartBytes = null, int? maxXmlElements = null, int? maxXmlCharacters = null)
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
            var partLimit = Math.Min(maxBytes - total, maxPartBytes is int bytes ? bytes : maxBytes);
            if (entry.Length > partLimit) return false;
            await using var stream = entry.Open();
            long part = 0;
            int read;
            while ((read = await stream.ReadAsync(buffer, token)) != 0)
            {
                if (read > partLimit - part) return false;
                part += read;
            }
            total += part;
        }
        long elements = 0;
        var defaults = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var overrides = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var manifest = archive.GetEntry("[Content_Types].xml");
        if (manifest is not null && !await CheckXmlAsync(manifest, true)) return false;
        foreach (var entry in archive.Entries)
        {
            if (ReferenceEquals(entry, manifest)) continue;
            var name = Uri.UnescapeDataString(entry.FullName);
            var extension = Path.GetExtension(name);
            if (!extension.Equals(".xml", StringComparison.OrdinalIgnoreCase) &&
                !extension.Equals(".rels", StringComparison.OrdinalIgnoreCase) &&
                !(overrides.TryGetValue(name, out var isXml) ? isXml : defaults.GetValueOrDefault(extension))) continue;
            if (!await CheckXmlAsync(entry, false)) return false;
        }
        return true;

        async Task<bool> CheckXmlAsync(ZipArchiveEntry entry, bool contentTypes)
        {
            token.ThrowIfCancellationRequested();
            using var xml = XmlReader.Create(entry.Open(), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = Math.Min(maxBytes, maxXmlCharacters ?? maxPartBytes ?? maxBytes),
                CloseInput = true,
                Async = true
            });
            while (await xml.ReadAsync())
            {
                token.ThrowIfCancellationRequested();
                if (xml.Depth > maxXmlDepth) return false;
                if (xml.NodeType != XmlNodeType.Element) continue;
                if (maxXmlElements is int limit && ++elements > limit) return false;
                if (!contentTypes || xml.Depth != 1) continue;
                var kind = xml.GetAttribute("ContentType");
                var isXml = kind is not null && (kind.EndsWith("+xml", StringComparison.OrdinalIgnoreCase) ||
                    kind.EndsWith("/xml", StringComparison.OrdinalIgnoreCase));
                if (xml.LocalName == "Default" && xml.GetAttribute("Extension") is string ext && !defaults.TryAdd("." + ext, isXml) ||
                    xml.LocalName == "Override" && xml.GetAttribute("PartName") is string part &&
                    !overrides.TryAdd(Uri.UnescapeDataString(part).TrimStart('/'), isXml))
                    throw new InvalidDataException("Duplicate content type declaration.");
            }
            return true;
        }
    }
}
