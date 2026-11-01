using System.Net;
using System.Net.Sockets;
using doc_reader.Infrastructure.Configuration;

namespace doc_reader.Infrastructure.AI;

internal sealed class InferenceHttpHandler : DelegatingHandler
{
    private readonly Uri[] _endpoints;
    private readonly InferenceCredential? _credential;

    internal InferenceHttpHandler(IEnumerable<Uri> endpoints, InferenceCredential? credential = null, HttpMessageHandler? transport = null)
        : base(transport ?? CreateTransport())
    {
        _endpoints = endpoints.ToArray();
        foreach (var endpoint in _endpoints) InferenceEndpointPolicy.Validate(endpoint, "inference endpoint");
        _credential = credential;
    }

    internal static SocketsHttpHandler CreateTransport() => new()
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        UseCookies = false,
        // Never resolve DNS: even localhost is pinned to a literal loopback address.
        ConnectCallback = async (context, token) =>
        {
            var address = InferenceEndpointPolicy.Address(context.DnsEndPoint.Host);
            if (!IPAddress.IsLoopback(address)) throw new HttpRequestException("Inference address is not local.");
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(address, context.DnsEndPoint.Port, token);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch { socket.Dispose(); throw; }
        }
    };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var uri = request.RequestUri;
        if (uri is null || !_endpoints.Any(endpoint => endpoint.Scheme == uri.Scheme && endpoint.Host == uri.Host && endpoint.Port == uri.Port) ||
            uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
            throw new HttpRequestException("Inference destination is not configured.");
        _credential?.Apply(request);
        try
        {
            var response = await base.SendAsync(request, token);
            if (response.IsSuccessStatusCode) return response;
            var status = response.StatusCode;
            response.Dispose();
            throw new HttpRequestException("Local inference request failed.", null, status);
        }
        catch (HttpRequestException exception)
        {
            // Provider body, reason phrase, URL and inner exception may contain secrets.
            throw new HttpRequestException("Local inference request failed.", null, exception.StatusCode);
        }
    }
}
