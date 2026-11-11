using System.Net.Http.Headers;
using System.Text.RegularExpressions;

namespace doc_reader.Infrastructure.Configuration;

public sealed class InferenceCredential
{
    private readonly string _value;
    private InferenceCredential(string value) => _value = value;
    internal static InferenceCredential? Read(IConfiguration configuration, string key = "INFERENCE_API_KEY")
    {
        var value = configuration[key];
        if (value is null) return null;
        if (!Regex.IsMatch(value, @"\A[A-Za-z0-9._~+/=-]+\z"))
            throw ConfigurationValue.Error(key, "must be a nonempty bearer token without whitespace or control characters");
        return new(value);
    }
    internal void Apply(HttpRequestMessage request) => request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _value);
    public override string ToString() => "[redacted]";
}
