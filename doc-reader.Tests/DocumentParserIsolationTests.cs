using System.Net;
using doc_reader.Api.Commands;
using doc_reader.Application.Models;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Documents;
using Xunit;

namespace doc_reader.Tests;

public sealed class DocumentParserIsolationTests
{
    private static readonly ExtractionSource Source = new("source", "sample.xlsx", "application/octet-stream", new string('a', 64));

    [Theory]
    [InlineData("0::/", "4096", "0", true)]
    [InlineData("0::/host", "4096", "0", false)]
    [InlineData("0::/", "max", "0", false)]
    [InlineData("0::/", "4096", "max", false)]
    [InlineData("0::/", "4096", "4096", false)]
    [InlineData("0::/", "8192", "0", false)]
    public void WorkerAcceptsOnlyTheConfiguredPrivateCgroupLimits(string membership, string memory, string swap, bool expected) =>
        Assert.Equal(expected, DocumentParserCommand.HasLimits([membership], memory, swap, 4096, 0));

    [Fact]
    public async Task WorkerResultRoundTripsSpreadsheetEvidenceAndRestoresCallerSource()
    {
        var synthetic = new ExtractionSource("isolated", "payload.xlsx", Source.MediaType, new string('0', 64));
        var cell = new SpreadsheetCell(1, SpreadsheetCellPresence.Present, SpreadsheetValueKind.Text, "sample");
        var table = new ExtractedSpreadsheetTable("sheet-1", "Sheet", [new SpreadsheetRow(1, [cell])]);
        var spreadsheet = new SpreadsheetExtractionResult(synthetic, "xlsx", [table]);
        var output = new DocumentExtractionResult(synthetic, "xlsx",
            [new(0, "sample", ExtractionSegmentKind.Table, table: new("sheet-1"))], spreadsheet: spreadsheet);
        var payload = Assert.IsType<byte[]>(await DocumentParserProtocol.EncodeResultAsync(output, 4096, default));
        Assert.Null(await DocumentParserProtocol.EncodeResultAsync(output, payload.Length - 1, default));
        Assert.Equal(payload, await DocumentParserProtocol.EncodeResultAsync(output, payload.Length, default));
        var decoded = DocumentParserProtocol.DecodeResult(Source, payload);
        Assert.Equal(Source, decoded.Source);
        Assert.Equal(Source, decoded.Spreadsheet!.Source);
        Assert.Equal(cell, Assert.Single(Assert.Single(Assert.Single(decoded.Spreadsheet.Tables).Rows).Cells));
        Assert.Equal("sheet-1", Assert.Single(decoded.Segments).Table!.TableId);
    }

    [Fact]
    public async Task ClientRejectsOversizeInputWithoutContactingWorkerAndBoundsResponse()
    {
        var handler = new Handler(() => new(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[17]) });
        using var client = new DocumentParserClient(new("/unused.sock", 8, 16, 1), new HttpClient(handler));
        var result = await client.ExtractAsync(Source, ".xlsx", new byte[9], new(), "version", default);
        Assert.Equal(ExtractionErrorCode.LimitExceeded, Assert.Single(result.Errors).Code);
        Assert.Equal(0, handler.Calls);
        result = await client.ExtractAsync(Source, ".xlsx", new byte[8], new(), "version", default);
        Assert.Equal(ExtractionErrorCode.LimitExceeded, Assert.Single(result.Errors).Code);
        Assert.Empty(result.Segments);
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task WorkerFailureOrInvalidPayloadReturnsNoPartialResult(HttpStatusCode status)
    {
        using var client = new DocumentParserClient(new("/unused.sock", 8, 128, 1),
            new HttpClient(new Handler(() => new(status) { Content = new StringContent("{\"Segments\":[") })));
        var result = await client.ExtractAsync(Source, ".xlsx", new byte[8], new(), "version", default);
        Assert.Equal(ExtractionErrorCode.ExtractionFailed, Assert.Single(result.Errors).Code);
        Assert.Empty(result.Segments);
        Assert.Null(result.Spreadsheet);
    }

    private sealed class Handler(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        internal int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(respond());
        }
    }
}
