using Microsoft.Extensions.Primitives;

namespace doc_reader.Api.Serialization;

internal static class MessageRequestHeaders
{
    internal static bool TryRead(HttpRequest request, out Guid? key)
    {
        key = null;
        if (!request.Headers.TryGetValue("Idempotency-Key", out StringValues values)) return true;
        if (values.Count != 1 || !Guid.TryParseExact(values[0], "D", out var parsed) || parsed == Guid.Empty) return false;
        key = parsed;
        return true;
    }
}
