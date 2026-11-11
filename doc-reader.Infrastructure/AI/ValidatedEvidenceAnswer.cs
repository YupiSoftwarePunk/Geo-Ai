using System.Text.Json;

namespace doc_reader.Infrastructure.AI;

// Model output is untrusted. Only exact excerpts of the supplied fragments can become an answer.
internal static class ValidatedEvidenceAnswer
{
    internal const string Instruction = "Return only a JSON object with a boolean conflict and a citations array. Each item must contain chunkId and quote. Copy each quote exactly from the retrieved document text for that chunkId. Include only quotes that answer the question. If relevant documents give conflicting values, dates or versions, set conflict to true. If the documents do not answer the question, return {\"conflict\":false,\"citations\":[]}. Do not invent identifiers, pages or text.";
    internal const string NoEvidence = "В доступных документах не найдено подтверждающих источников.";
    internal const string Unverified = "Не удалось проверить выдержки модели. Уточните запрос или повторите попытку.";
    internal const string ConflictingVersions = "В источниках возможны противоречия или несовместимые версии. Уточните актуальные данные.";

    internal static bool HasConflictingVersions(IReadOnlyList<doc_reader.Domain.Entities.DocumentFragmentReference> fragments) =>
        fragments.GroupBy(fragment => fragment.DocumentId).Any(group =>
            group.Select(fragment => (fragment.ContentHash, fragment.ExtractionKey)).Distinct().Skip(1).Any());

    internal static (string Answer, HashSet<Guid> ChunkIds) Validate(string output, IReadOnlyList<(Guid ChunkId, string Text)> evidence)
    {
        var rejected = (Unverified, new HashSet<Guid>());
        try
        {
            using var json = JsonDocument.Parse(output);
            if (json.RootElement.ValueKind != JsonValueKind.Object || !json.RootElement.TryGetProperty("citations", out var citations) ||
                citations.ValueKind != JsonValueKind.Array || citations.GetArrayLength() > evidence.Count) return rejected;
            if (json.RootElement.TryGetProperty("conflict", out var conflict))
            {
                if (conflict.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return rejected;
                // Treat a model warning conservatively; absence of a warning does not prove consistency.
                if (conflict.GetBoolean()) return (ConflictingVersions, new HashSet<Guid>());
            }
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
            return verified.Count == 0
                ? (NoEvidence, ids)
                : ("Выдержки из документов:\n\n" + string.Join("\n\n", verified) +
                   "\n\nПроверьте применимость и актуальность выдержек в источниках.", ids);
        }
        catch (JsonException) { return rejected; }
    }
}
