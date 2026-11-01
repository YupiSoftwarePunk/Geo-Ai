using System.Net;

namespace doc_reader.Infrastructure.Configuration;

internal static class InferenceEndpointPolicy
{
    internal static IPAddress Address(string host) => host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        ? IPAddress.Loopback : IPAddress.Parse(host.Trim('[', ']'));

    internal static void Validate(Uri uri, string key)
    {
        if (uri.Scheme is not ("http" or "https") || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0 ||
            !(uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
              IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip) && IPAddress.IsLoopback(ip)))
            throw ConfigurationValue.Error(key, "must be a loopback IP or localhost HTTP(S) URL without credentials, query or fragment");
    }
}
