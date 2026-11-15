using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using doc_reader.Application.Models;
using doc_reader.Infrastructure.Configuration;

namespace doc_reader.Infrastructure.Documents;

internal sealed class DocumentParserClient(DocumentParserOptions options, HttpClient http) : IDisposable
{
    private readonly SemaphoreSlim admission = new(1);

    internal DocumentParserClient(DocumentParserOptions options) : this(options, CreateClient(options)) { }

    private static HttpClient CreateClient(DocumentParserOptions options)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            UseCookies = false,
            AllowAutoRedirect = false,
            ConnectCallback = async (_, token) =>
            {
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(options.SocketPath), token);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch { socket.Dispose(); throw; }
            }
        };
        return new(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    internal async Task<DocumentExtractionResult> ExtractAsync(ExtractionSource source, string extension, ReadOnlyMemory<byte> input,
        DocumentExtractionOptions extraction, string version, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (input.Length > options.MaxInputBytes) return Failure(ExtractionErrorCode.LimitExceeded);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));
        try
        {
            await admission.WaitAsync(deadline.Token);
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "http://document-parser" + DocumentParserProtocol.Route)
                {
                    Content = new ReadOnlyMemoryContent(input)
                };
                request.Headers.Add(DocumentParserProtocol.FormatHeader, extension);
                request.Headers.Add(DocumentParserProtocol.OptionsHeader, DocumentParserProtocol.EncodeOptions(extraction));
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
                if (response.StatusCode == HttpStatusCode.RequestEntityTooLarge ||
                    response.Content.Headers.ContentLength > options.MaxResultBytes) return Failure(ExtractionErrorCode.LimitExceeded);
                if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength is not > 0)
                    return Failure(ExtractionErrorCode.ExtractionFailed);

                var bytes = new byte[(int)response.Content.Headers.ContentLength.Value];
                await using var body = await response.Content.ReadAsStreamAsync(deadline.Token);
                await body.ReadExactlyAsync(bytes, deadline.Token);
                var result = DocumentParserProtocol.DecodeResult(source, bytes);
                token.ThrowIfCancellationRequested();
                if (extraction.MaxSegments is int maxSegments && result.Segments.Count > maxSegments ||
                    extraction.MaxCharacters is int maxCharacters && result.Segments.Sum(segment => (long)segment.Text.Length) > maxCharacters)
                    return Failure(ExtractionErrorCode.LimitExceeded);
                return result;
            }
            finally { admission.Release(); }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return Failure(ExtractionErrorCode.ExtractionFailed); }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or ArgumentException)
        {
            token.ThrowIfCancellationRequested();
            return Failure(ExtractionErrorCode.ExtractionFailed);
        }

        DocumentExtractionResult Failure(ExtractionErrorCode code) => new(source, version, [], errors: [new(code)]);
    }

    public void Dispose()
    {
        http.Dispose();
        admission.Dispose();
    }
}
