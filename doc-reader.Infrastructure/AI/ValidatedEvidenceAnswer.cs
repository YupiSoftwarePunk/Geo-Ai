using System.Text.Json;

namespace doc_reader.Infrastructure.AI;

// Model output is untrusted. Only exact excerpts of the supplied fragments can become an answer.
internal static class ValidatedEvidenceAnswer
{
    internal const string Instruction = "Return only a JSON object with a boolean conflict and a citations array. Each item must contain chunkId and quote. Copy each quote exactly from the retrieved document text for that chunkId. Include every quote needed to answer all parts of the question. Set conflict to true only if sources make incompatible claims about the same attribute of the same entity at the same time. Different entities, locations or layers may have different values without contradiction. If the documents do not answer the question, return {\"conflict\":false,\"citations\":[]}. Do not invent identifiers, pages or text.";
    internal const string NoEvidence = "В доступных документах не найдено подтверждающих источников.";
    internal const string Unverified = "Не удалось проверить выдержки модели. Уточните запрос или повторите попытку.";
    internal const string ConflictingVersions = "В источниках возможны противоречия или несовместимые версии. Уточните актуальные данные.";
    internal const string CitationSchema = """{"type":"object","properties":{"conflict":{"type":"boolean"},"citations":{"type":"array","items":{"type":"object","properties":{"chunkId":{"type":"string"},"quote":{"type":"string"}},"required":["chunkId","quote"],"additionalProperties":false}}},"required":["conflict","citations"],"additionalProperties":false}""";
    internal const string RelevanceSchema = """{"type":"object","properties":{"supported":{"type":"boolean"}},"required":["supported"],"additionalProperties":false}""";

    internal static bool HasConflictingVersions(IReadOnlyList<doc_reader.Domain.Entities.DocumentFragmentReference> fragments) =>
        fragments.GroupBy(fragment => fragment.DocumentId).Any(group =>
            group.Select(fragment => (fragment.ContentHash, fragment.ExtractionKey)).Distinct().Skip(1).Any());

    internal static bool HasConflictingFamilies(IReadOnlyList<doc_reader.Application.Models.SourceDocument> documents,
        IReadOnlyList<doc_reader.Domain.Entities.DocumentFragmentReference> fragments)
    {
        var included = fragments.Select(fragment => fragment.DocumentId).ToHashSet();
        return documents.Where(document => document.DocumentId.HasValue && document.VersionFamilyId.HasValue)
            .GroupBy(document => document.VersionFamilyId!.Value)
            .Any(group => group.Any(document => included.Contains(document.DocumentId!.Value)) &&
                group.Select(document => document.ContentHash).Distinct(StringComparer.Ordinal).Skip(1).Any());
    }

    internal static (string Answer, HashSet<Guid> ChunkIds) Validate(string output, IReadOnlyList<(Guid ChunkId, string Text)> evidence) =>
        Validate(output, evidence, out _);

    internal static (string Answer, HashSet<Guid> ChunkIds) Validate(string output, IReadOnlyList<(Guid ChunkId, string Text)> evidence, out string diagnostic)
    {
        var rejected = (Unverified, new HashSet<Guid>());
        diagnostic = "invalid_schema_root";
        try
        {
            using var json = ParseModelJson(output);
            if (json.RootElement.ValueKind != JsonValueKind.Object) return rejected;
            if (json.RootElement.TryGetProperty("conflict", out var conflict))
            {
                if (conflict.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) { diagnostic = "invalid_schema_conflict"; return rejected; }
                // Treat a model warning conservatively; absence of a warning does not prove consistency.
                if (conflict.GetBoolean()) { diagnostic = "conflict"; return (ConflictingVersions, new HashSet<Guid>()); }
            }
            if (!json.RootElement.TryGetProperty("citations", out var citations) || citations.ValueKind != JsonValueKind.Array)
            { diagnostic = "invalid_schema_citations"; return rejected; }
            var verified = new List<string>();
            var ids = new HashSet<Guid>();
            var uniqueQuotes = new HashSet<(Guid ChunkId, string Quote)>();
            foreach (var item in citations.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("chunkId", out var idElement) ||
                    idElement.ValueKind != JsonValueKind.String || !Guid.TryParse(idElement.GetString(), out var id) ||
                    !item.TryGetProperty("quote", out var quoteElement) || quoteElement.ValueKind != JsonValueKind.String)
                { diagnostic = "invalid_schema_citation_item"; return rejected; }
                var quote = quoteElement.GetString();
                if (!evidence.Any(e => e.ChunkId == id)) { diagnostic = "unknown_fragment"; return rejected; }
                if (string.IsNullOrWhiteSpace(quote) || !evidence.Any(e => e.ChunkId == id && e.Text.Contains(quote, StringComparison.Ordinal)))
                { diagnostic = "quote_mismatch"; return rejected; }
                ids.Add(id);
                if (uniqueQuotes.Add((id, quote))) verified.Add(quote);
            }
            diagnostic = verified.Count == 0 ? "no_citations" : "citations_verified";
            return verified.Count == 0
                ? (NoEvidence, ids)
                : ("Выдержки из документов:\n\n" + string.Join("\n\n", verified) +
                   "\n\nПроверьте применимость и актуальность выдержек в источниках.", ids);
        }
        catch (JsonException) { diagnostic = "invalid_json"; return rejected; }
    }

    internal static JsonDocument ParseModelJson(string output)
    {
        var text = output.Trim();
        if (text.StartsWith("```", StringComparison.Ordinal) && text.EndsWith("```", StringComparison.Ordinal))
        {
            var newline = text.IndexOf('\n');
            if (newline < 0 || text.Length - newline < 4) throw new JsonException();
            var language = text[3..newline].Trim();
            if (language.Length > 0 && !language.Equals("json", StringComparison.OrdinalIgnoreCase)) throw new JsonException();
            text = text[(newline + 1)..^3].Trim();
        }
        return JsonDocument.Parse(text);
    }

    // Call only after Validate has accepted every citation. Never extract unverified model text.
    internal static IReadOnlyList<(Guid ChunkId, string Quote)> ReadVerifiedQuotes(string output)
    {
        using var json = ParseModelJson(output);
        return json.RootElement.GetProperty("citations").EnumerateArray()
            .Select(item => (item.GetProperty("chunkId").GetGuid(), item.GetProperty("quote").GetString()!))
            .Distinct().ToArray();
    }

    // Keep the first line (often a table header) and complete lines surrounding
    // each already-validated quote; the pieces need not be adjacent.
    internal static string RelevanceContext(string text, IReadOnlyList<string> quotes)
    {
        var firstNewline = text.IndexOf('\n');
        var pieces = new List<string> { firstNewline < 0 ? text : text[..firstNewline] };
        foreach (var quote in quotes)
        {
            var position = text.IndexOf(quote, StringComparison.Ordinal);
            if (position < 0) throw new InvalidOperationException("Verified quote is missing from its evidence.");
            var previous = position == 0 ? -1 : text.LastIndexOf('\n', position - 1);
            var next = text.IndexOf('\n', position + quote.Length);
            pieces.Add(text[(previous + 1)..(next < 0 ? text.Length : next)]);
        }
        return string.Join("\n", pieces.Where(piece => !string.IsNullOrWhiteSpace(piece)).Distinct(StringComparer.Ordinal));
    }
}
