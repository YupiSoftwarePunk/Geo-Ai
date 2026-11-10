using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using doc_reader.Infrastructure.Configuration;

namespace doc_reader.Infrastructure.AI;

internal sealed class OpenAiEmbeddingClient(HttpClient http, string model)
{
    internal async Task<float[][]> EmbedAsync(IReadOnlyList<string> texts, CancellationToken token)
    {
        using var response = await http.PostAsJsonAsync("embeddings", new { model, input = texts }, token);
        response.EnsureSuccessStatusCode();
        using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(token), cancellationToken: token);
        var data = body.RootElement.GetProperty("data");
        if (data.GetArrayLength() != texts.Count) throw new InvalidOperationException("Invalid embedding response.");
        var vectors = new float[texts.Count][];
        foreach (var item in data.EnumerateArray())
        {
            var index = item.GetProperty("index").GetInt32();
            if (index < 0 || index >= vectors.Length || vectors[index] is not null) throw new InvalidOperationException("Invalid embedding response.");
            vectors[index] = item.GetProperty("embedding").EnumerateArray().Select(value => value.GetSingle()).ToArray();
        }
        return vectors;
    }

    internal static HttpMessageHandler CreateHandler(EmbeddingOptions options)
    {
        var endpoint = options.BaseUrl!;
        var transport = new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false };
        transport.ConnectCallback = async (context, token) =>
        {
            var addresses = endpoint.Host == "embedding"
                ? await Dns.GetHostAddressesAsync("embedding", token)
                : [InferenceEndpointPolicy.Address(endpoint.Host)];
            if (addresses.Length == 0 || addresses.Any(address => !Allowed(address, endpoint.Host == "embedding")))
                throw new HttpRequestException("Embedding destination is not permitted.");
            var socket = new Socket(addresses[0].AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try { await socket.ConnectAsync(addresses[0], context.DnsEndPoint.Port, token); return new NetworkStream(socket, ownsSocket: true); }
            catch { socket.Dispose(); throw; }
        };
        return new EmbeddingHandler(endpoint, options.Credential, transport);
    }

    private static bool Allowed(IPAddress address, bool service)
    {
        if (!service) return IPAddress.IsLoopback(address);
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        var bytes = address.GetAddressBytes();
        return bytes[0] == 10 || bytes[0] == 172 && bytes[1] is >= 16 and <= 31 || bytes[0] == 192 && bytes[1] == 168;
    }

    private sealed class EmbeddingHandler(Uri endpoint, InferenceCredential? credential, HttpMessageHandler transport) : DelegatingHandler(transport)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri;
            if (uri is null || uri.Scheme != endpoint.Scheme || uri.Host != endpoint.Host || uri.Port != endpoint.Port || uri.AbsolutePath != "/v1/embeddings" || uri.Query.Length != 0 || uri.Fragment.Length != 0)
                throw new HttpRequestException("Embedding destination is not permitted.");
            credential?.Apply(request);
            try { return await base.SendAsync(request, token); }
            catch (HttpRequestException exception) { throw new HttpRequestException("Embedding request failed.", null, exception.StatusCode); }
        }
    }
}
