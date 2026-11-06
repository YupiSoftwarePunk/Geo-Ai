using System.Text;
using doc_reader.Application.Models;
using doc_reader.Infrastructure.Documents;
using Xunit;

namespace doc_reader.Tests;

public sealed class TextDocumentExtractorTests
{
    private static ExtractionSource Source(string name = "источник.txt") => new("document-id", name, "text/plain", new string('a', 64));

    public static IEnumerable<object[]> UnicodeEncodings()
    {
        yield return [new UTF8Encoding(false, true)];
        yield return [new UTF8Encoding(true, true)];
        yield return [new UnicodeEncoding(false, true, true)];
        yield return [new UnicodeEncoding(true, true, true)];
        yield return [new UTF32Encoding(false, true, true)];
        yield return [new UTF32Encoding(true, true, true)];
    }

    [Theory]
    [MemberData(nameof(UnicodeEncodings))]
    public async Task UnicodeRetainsRussianEmojiAndNormalizesLineEndings(Encoding encoding)
    {
        const string text = "Скважина Ёж №17 🙂\r\nКерн\rПористость\n";
        var bytes = encoding.GetPreamble().Concat(encoding.GetBytes(text)).ToArray();
        var source = Source();
        var result = await new TextDocumentExtractor().ExtractAsync(source, bytes, default);
        Assert.Same(source, result.Source);
        Assert.Equal(ExtractionOutcome.Succeeded, result.Outcome);
        var segment = Assert.Single(result.Segments);
        Assert.Equal("Скважина Ёж №17 🙂\nКерн\nПористость\n", segment.Text);
        Assert.Empty(segment.SectionPath);
        Assert.Null(segment.Page);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public async Task LegacyEncodingMustBeExplicitAndHasDistinctVersionAndWarning()
    {
        var encoding = CodePagesEncodingProvider.Instance.GetEncoding(1251)!;
        var bytes = encoding.GetBytes("Русский керн Ёж");
        var standard = new TextDocumentExtractor();
        var legacy = new TextDocumentExtractor(TextFileEncoding.Windows1251);
        var failure = await standard.ExtractAsync(Source(), bytes, default);
        Assert.Equal(ExtractionOutcome.Failed, failure.Outcome);
        Assert.Equal(ExtractionErrorCode.InvalidEncoding, Assert.Single(failure.Errors).Code);
        var result = await legacy.ExtractAsync(Source(), bytes, default);
        Assert.Equal("Русский керн Ёж", Assert.Single(result.Segments).Text);
        Assert.Equal(ExtractionWarningCode.LegacyEncodingUsed, Assert.Single(result.Warnings).Code);
        Assert.Equal(ExtractionOutcome.SucceededWithWarnings, result.Outcome);
        Assert.NotEqual(standard.Version, legacy.Version);
        var unicode = new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes("Юникод 🙂")).ToArray();
        var overridden = await legacy.ExtractAsync(Source(), unicode, default);
        Assert.Equal("Юникод 🙂", Assert.Single(overridden.Segments).Text);
        Assert.Empty(overridden.Warnings);
    }

    [Theory]
    [InlineData(new byte[] { 0xc3, 0x28 })]
    [InlineData(new byte[] { 0xef, 0xbb, 0xbf, 0xe2, 0x82 })]
    [InlineData(new byte[] { 0xff, 0xfe, 0x41 })]
    [InlineData(new byte[] { 0xfe, 0xff, 0xd8, 0 })]
    [InlineData(new byte[] { 0xff, 0xfe, 0, 0, 0, 0, 0x11, 0 })]
    public async Task InvalidUnicodeNeverProducesReplacementTextOrIndexableResult(byte[] bytes)
    {
        var result = await new TextDocumentExtractor().ExtractAsync(Source(), bytes, default);
        Assert.Equal(ExtractionOutcome.Failed, result.Outcome);
        Assert.False(result.CanIndex);
        Assert.Empty(result.Segments);
        Assert.Equal(ExtractionErrorCode.InvalidEncoding, Assert.Single(result.Errors).Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \r\n\t")]
    [InlineData("\ufeff")]
    public async Task EmptyOrBomOnlyIsNotIndexable(string text)
    {
        var result = await new TextDocumentExtractor().ExtractAsync(Source(), Encoding.UTF8.GetBytes(text), default);
        Assert.Equal(ExtractionOutcome.Empty, result.Outcome);
        Assert.False(result.CanIndex);
        Assert.Empty(result.Segments);
    }

    [Fact]
    public async Task NulAndUnsupportedFormatsFailAndCancellationPropagates()
    {
        var extractor = new TextDocumentExtractor();
        var binary = await extractor.ExtractAsync(Source(), new byte[] { 65, 0, 66, 0 }, default);
        Assert.Equal(ExtractionErrorCode.CorruptFile, Assert.Single(binary.Errors).Code);
        Assert.False(binary.CanIndex);
        var unsupported = await extractor.ExtractAsync(Source("file.pdf"), Encoding.UTF8.GetBytes("text"), default);
        Assert.Equal(ExtractionErrorCode.UnsupportedFormat, Assert.Single(unsupported.Errors).Code);
        Assert.True(extractor.Supports(".MD"));
        Assert.False(extractor.Supports(".pdf"));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => extractor.ExtractAsync(Source(), new byte[] { 65 }, cts.Token));
    }

    [Fact]
    public async Task MarkdownPreservesHierarchySetextInlineSyntaxAndBodyOrder()
    {
        const string text = "Введение\n\n# Геология #\nТекст **керна**\n\n### Проба\nДанные\n\n## Анализы\nПористость\n\nНовый раздел\nпродолжение\n===\nФинал\n";
        var result = await new TextDocumentExtractor().ExtractAsync(Source("plan.MD"), Encoding.UTF8.GetBytes(text), default);
        var headings = result.Segments.Where(s => s.Kind == ExtractionSegmentKind.Heading).ToArray();
        Assert.Equal(new[] { "Геология", "Проба", "Анализы", "Новый раздел\nпродолжение" }, headings.Select(s => s.Text));
        Assert.Equal(new int?[] { 1, 3, 2, 1 }, headings.Select(s => s.HeadingLevel));
        Assert.Equal(new[] { "Геология", "Проба" }, headings[1].SectionPath);
        Assert.Equal(new[] { "Геология", "Анализы" }, headings[2].SectionPath);
        Assert.Single(headings[3].SectionPath);
        Assert.Equal("Введение\n", result.Segments[0].Text);
        Assert.Contains(result.Segments, s => s.Text.Contains("Текст **керна**", StringComparison.Ordinal) && s.SectionPath.SequenceEqual(new[] { "Геология" }));
        Assert.Equal(Enumerable.Range(0, result.Segments.Count), result.Segments.Select(s => s.Ordinal));
        Assert.All(result.Segments, s => Assert.Null(s.Page));
    }

    [Fact]
    public async Task CodeFencesAndIndentedCodeDoNotCreateHeadings()
    {
        const string text = "# Настоящий\n````cs\n# Не раздел\nЛожный\n===\n```\n## Ещё код\n````\n~~~\n# Тоже код\n~~~\n    # Отступ\n\n## Конец\nТекст";
        var result = await new TextDocumentExtractor().ExtractAsync(Source("code.md"), Encoding.UTF8.GetBytes(text), default);
        Assert.Equal(new[] { "Настоящий", "Конец" }, result.Segments.Where(s => s.Kind == ExtractionSegmentKind.Heading).Select(s => s.Text));
        Assert.Contains(result.Segments, s => s.Text.Contains("# Не раздел", StringComparison.Ordinal) && s.Text.Contains("## Ещё код", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SetextSubsectionsAndLongBodyAreNotTruncatedAndLegacyMarkdownKeepsHeadings()
    {
        var body = string.Join('\n', Enumerable.Repeat("Длинное описание керна и проб.", 10000));
        var text = "# Геология\n\nПроба\n---\n" + body;
        var result = await new TextDocumentExtractor().ExtractAsync(Source("long.md"), Encoding.UTF8.GetBytes(text), default);
        var last = result.Segments[^1];
        Assert.Equal(body, last.Text);
        Assert.Equal(new[] { "Геология", "Проба" }, last.SectionPath);
        Assert.Equal(2, result.Segments.Single(s => s.Text == "Проба").HeadingLevel);
        var bytes = CodePagesEncodingProvider.Instance.GetEncoding(1251)!.GetBytes("# Геология\r\n\r\nКерн Ёж");
        var legacy = await new TextDocumentExtractor(TextFileEncoding.Windows1251).ExtractAsync(Source("legacy.md"), bytes, default);
        Assert.Equal("Геология", legacy.Segments[0].Text);
        Assert.Equal(ExtractionSegmentKind.Heading, legacy.Segments[0].Kind);
        Assert.Equal(new[] { "Геология" }, legacy.Segments[^1].SectionPath);
        Assert.Contains("Керн Ёж", legacy.Segments[^1].Text);
    }

    [Theory]
    [InlineData("#not-heading\n\n---\n\n> # quote\n\n- item\n---\n\n####### seven")]
    [InlineData("```\n# unclosed\n===")]
    [InlineData("<pre>\n# html\n</pre>")]
    [InlineData("#\n\n### ###")]
    public async Task NonHeadingsAndOpaqueBlocksRemainText(string text)
    {
        var result = await new TextDocumentExtractor().ExtractAsync(Source("plain.md"), Encoding.UTF8.GetBytes(text), default);
        Assert.DoesNotContain(result.Segments, s => s.Kind == ExtractionSegmentKind.Heading);
        Assert.Equal(text, string.Join('\n', result.Segments.Select(s => s.Text)));
    }
}
