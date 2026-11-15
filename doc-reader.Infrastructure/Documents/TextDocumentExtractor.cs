using System.Text;
using doc_reader.Application.Contracts;
using doc_reader.Application.Models;

namespace doc_reader.Infrastructure.Documents;

public enum TextFileEncoding { Utf8, Windows1251 }

// Encoding is explicit for BOM-less legacy files. A Unicode BOM always takes precedence.
public sealed class TextDocumentExtractor : IDocumentTextExtractor
{
    private readonly TextFileEncoding encoding;
    private readonly int? maxCharacters;
    public string Version => encoding == TextFileEncoding.Utf8 ? "text-v1:utf8" : "text-v1:windows1251";

    public TextDocumentExtractor(TextFileEncoding encoding = TextFileEncoding.Utf8, int? maxCharacters = null)
    {
        if (!Enum.IsDefined(encoding)) throw new ArgumentOutOfRangeException(nameof(encoding));
        this.encoding = encoding;
        if (maxCharacters is <= 0) throw new ArgumentOutOfRangeException(nameof(maxCharacters));
        this.maxCharacters = maxCharacters;
    }

    public bool Supports(string extension) => extension.Equals(".txt", StringComparison.OrdinalIgnoreCase) ||
        extension.Equals(".md", StringComparison.OrdinalIgnoreCase);

    public Task<DocumentExtractionResult> ExtractAsync(ExtractionSource source, ReadOnlyMemory<byte> content, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        token.ThrowIfCancellationRequested();
        if (!Supports(Path.GetExtension(source.FileName))) return Task.FromResult(Failure(source, ExtractionErrorCode.UnsupportedFormat));
        return ExtractTextAsync(source, content, token, Path.GetExtension(source.FileName).Equals(".md", StringComparison.OrdinalIgnoreCase));
    }

    internal Task<DocumentExtractionResult> ExtractTextAsync(ExtractionSource source, ReadOnlyMemory<byte> content, CancellationToken token, bool markdown = false)
    {
        token.ThrowIfCancellationRequested();
        string text;
        bool legacy;
        try
        {
            text = Decode(content.Span, out legacy);
        }
        catch (DecoderFallbackException)
        {
            return Task.FromResult(Failure(source, ExtractionErrorCode.InvalidEncoding));
        }
        catch (ExtractionLimitExceededException) { return Task.FromResult(Failure(source, ExtractionErrorCode.LimitExceeded)); }
        token.ThrowIfCancellationRequested();
        // NUL is not readable TXT/MD content (and commonly indicates BOM-less UTF-16 or binary input).
        if (text.Contains('\0')) return Task.FromResult(Failure(source, ExtractionErrorCode.CorruptFile));
        text = text.ReplaceLineEndings("\n");
        IReadOnlyList<ExtractionSegment> segments = markdown
            ? MarkdownTextSegments.Extract(text, token)
            : string.IsNullOrWhiteSpace(text) ? [] : [new(0, text)];
        token.ThrowIfCancellationRequested();
        return Task.FromResult(new DocumentExtractionResult(source, Version, segments,
            legacy ? [new(ExtractionWarningCode.LegacyEncodingUsed)] : []));
    }

    private DocumentExtractionResult Failure(ExtractionSource source, ExtractionErrorCode code) =>
        new(source, Version, [], errors: [new(code)]);

    internal string Decode(ReadOnlySpan<byte> bytes, out bool legacy)
    {
        legacy = false;
        string DecodeBounded(Encoding selected, ReadOnlySpan<byte> data)
        {
            if (maxCharacters.HasValue && selected.GetCharCount(data) > maxCharacters.Value)
                throw new ExtractionLimitExceededException();
            return selected.GetString(data);
        }
        // UTF-32 LE must be checked before its UTF-16 LE prefix.
        if (bytes.StartsWith(new byte[] { 0xff, 0xfe, 0, 0 })) return DecodeBounded(new UTF32Encoding(false, false, true), bytes[4..]);
        if (bytes.StartsWith(new byte[] { 0, 0, 0xfe, 0xff })) return DecodeBounded(new UTF32Encoding(true, false, true), bytes[4..]);
        if (bytes.StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) return DecodeBounded(new UTF8Encoding(false, true), bytes[3..]);
        if (bytes.StartsWith(new byte[] { 0xff, 0xfe })) return DecodeBounded(new UnicodeEncoding(false, false, true), bytes[2..]);
        if (bytes.StartsWith(new byte[] { 0xfe, 0xff })) return DecodeBounded(new UnicodeEncoding(true, false, true), bytes[2..]);
        if (encoding == TextFileEncoding.Utf8) return DecodeBounded(new UTF8Encoding(false, true), bytes);
        legacy = true;
        // Obtain a strict code page instance without changing global Encoding defaults.
        return DecodeBounded(CodePagesEncodingProvider.Instance.GetEncoding(1251, EncoderFallback.ExceptionFallback,
            DecoderFallback.ExceptionFallback)!, bytes);
    }
}
