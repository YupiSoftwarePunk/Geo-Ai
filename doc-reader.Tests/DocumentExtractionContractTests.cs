using doc_reader.Application.Models;
using Xunit;

namespace doc_reader.Tests;

public sealed class DocumentExtractionContractTests
{
    private static ExtractionSource Source() => new("server-id", "источник.txt", "text/plain", new string('a', 64));

    [Theory]
    [InlineData(false, false, false, ExtractionOutcome.Empty)]
    [InlineData(false, true, false, ExtractionOutcome.Empty)]
    [InlineData(false, false, true, ExtractionOutcome.Failed)]
    [InlineData(true, false, true, ExtractionOutcome.Partial)]
    [InlineData(true, false, false, ExtractionOutcome.Succeeded)]
    [InlineData(true, true, false, ExtractionOutcome.SucceededWithWarnings)]
    public void OutcomeIsDerivedAndPartialOrEmptyCannotBeIndexed(bool text, bool warning, bool error, ExtractionOutcome expected)
    {
        var result = new DocumentExtractionResult(Source(), "extractor-v1", text ? [new(0, "Русский керн")] : [],
            warning ? [new(ExtractionWarningCode.MissingLocationMetadata)] : [], error ? [new(ExtractionErrorCode.CorruptFile)] : []);
        Assert.Equal(expected, result.Outcome);
        Assert.Equal(expected is ExtractionOutcome.Succeeded or ExtractionOutcome.SucceededWithWarnings, result.CanIndex);
    }

    [Fact]
    public void CoordinatesAndUnicodeArePreservedAndInputCollectionsAreCopied()
    {
        var sections = new[] { "Раздел", "Подраздел" };
        var segment = new ExtractionSegment(0, "Керн 🙂\t17", ExtractionSegmentKind.Table, 3, sections,
            table: new("table-1", "Лист", 2, 4, 1, 3));
        var segments = new[] { segment };
        var warnings = new[] { new ExtractionWarning(ExtractionWarningCode.UnsupportedElement, 0) };
        var result = new DocumentExtractionResult(Source(), "v1", segments, warnings);
        sections[0] = "changed"; segments[0] = new(0, "changed"); warnings[0] = new(ExtractionWarningCode.LegacyEncodingUsed);
        Assert.Equal("Раздел", result.Segments[0].SectionPath[0]);
        Assert.Equal("Керн 🙂\t17", result.Segments[0].Text);
        Assert.Equal(3, segment.Page); Assert.Equal(4, segment.Table!.EndRow);
        Assert.Equal(ExtractionWarningCode.UnsupportedElement, result.Warnings[0].Code);
        Assert.Null(new ExtractionSegment(0, "text").Page);
    }

    [Theory]
    [InlineData("../file.txt")]
    [InlineData("C:\\private.txt")]
    [InlineData("folder/file.txt")]
    public void SourceNameDoesNotAcceptStoragePaths(string name) =>
        Assert.Throws<ArgumentException>(() => new ExtractionSource("id", name, "text/plain", new string('a', 64)));

    [Fact]
    public void InvalidCoordinatesKindsOrderAndDiagnosticsAreRejected()
    {
        Assert.Throws<ArgumentException>(() => new ExtractionSegment(0, " "));
        Assert.Throws<ArgumentException>(() => new ExtractionSegment(0, "text", page: 0));
        Assert.Throws<ArgumentException>(() => new ExtractionSegment(0, "text", headingLevel: 1));
        Assert.Throws<ArgumentException>(() => new ExtractionSegment(0, "heading", ExtractionSegmentKind.Heading));
        Assert.Throws<ArgumentException>(() => new ExtractionSegment(0, "table", ExtractionSegmentKind.Table));
        Assert.Throws<ArgumentException>(() => new ExtractionTableLocation("table", startRow: 4, endRow: 2));
        Assert.Throws<ArgumentException>(() => new ExtractionTableLocation("table", endColumn: 2));
        Assert.Throws<ArgumentException>(() => new DocumentExtractionResult(Source(), "v1", [new(1, "gap")]));
        Assert.Throws<ArgumentException>(() => new DocumentExtractionResult(Source(), "v1", [new(0, "a"), new(0, "b")]));
        Assert.Throws<ArgumentException>(() => new DocumentExtractionResult(Source(), "v1", [], errors: [new((ExtractionErrorCode)999)]));
        Assert.Throws<ArgumentException>(() => new DocumentExtractionResult(Source(), "v1", [], warnings: [new(ExtractionWarningCode.UnsupportedElement, 0)]));
    }
}
