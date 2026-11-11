using System.Text.Json;

namespace doc_reader.Infrastructure.AI;

// Model output is untrusted. Only exact excerpts of the supplied fragments can become an answer.
internal static class ValidatedEvidenceAnswer
{
    internal const string Instruction = "Return only a JSON object with a citations array. Each item must contain chunkId and quote. Copy each quote exactly from the retrieved document text for that chunkId. Include only quotes that answer the question. If the documents do not answer it, return {\"citations\":[]}. Do not invent identifiers, pages or text.";
    internal const string NoEvidence = "В доступных документах не найдено подтверждающих источников.";

    internal static (string Answer, HashSet<Guid> ChunkIds) Validate(string output, IReadOnlyList<(Guid ChunkId, string Text)> evidence)
    {
        var rejected = (NoEvidence, new HashSet<Guid>());
        try
        {
            using var json = JsonDocument.Parse(output);
            if (json.RootElement.ValueKind != JsonValueKind.Object || !json.RootElement.TryGetProperty("citations", out var citations) ||
                citations.ValueKind != JsonValueKind.Array || citations.GetArrayLength() > evidence.Count) return rejected;
            var verified = new List<string>();
            var ids = new HashSet<Guid>();
            foreach (var item in citations.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("chunkId", out var idElement) ||
                    idElement.ValueKind != JsonValueKind.String || !Guid.TryParse(idElement.GetString(), out var id) ||
                    !item.TryGetProperty("quote", out var quoteElement) || quoteElement.ValueKind != JsonValueKind.String)
                    return rejected;
                var quote = quoteElement.GetString();
                if (string.IsNullOrWhiteSpace(quote) || !evidence.Any(e => e.ChunkId == id && e.Text.Contains(quote, StringComparison.Ordinal)))
                    return rejected;
                if (ids.Add(id)) verified.Add(quote);
            }
            return verified.Count == 0 ? rejected : ("Подтверждённые выдержки из документов:\n\n" + string.Join("\n\n", verified), ids);
        }
        catch (JsonException) { return rejected; }
    }
}
