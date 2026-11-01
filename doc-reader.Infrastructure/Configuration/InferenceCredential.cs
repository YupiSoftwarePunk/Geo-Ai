using System.Net.Http.Headers;
using System.Text.RegularExpressions;

namespace doc_reader.Infrastructure.Configuration;

public sealed class InferenceCredential
{
    private readonly string _value;
    private InferenceCredential(string value) => _value = value;
    internal static InferenceCredential? Read(IConfiguration configuration)
    {
        var value = configuration["INFERENCE_API_KEY"];
        if (value is null) return null;
        if (!Regex.IsMatch(value, @"\A[A-Za-z0-9._~+/=-]+\z"))
            throw ConfigurationValue.Error("INFERENCE_API_KEY", "must be a nonempty bearer token without whitespace or control characters");
        return new(value);
    }
    internal void Apply(HttpRequestMessage request) => request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _value);
    public override string ToString() => "[redacted]";
}
