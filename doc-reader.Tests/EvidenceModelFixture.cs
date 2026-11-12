using System.Text.Json;

namespace doc_reader.Tests;

// Simulate the evidence contract using only excerpts actually delivered to the model.
internal static class EvidenceModelFixture
{
    internal static string Respond(JsonElement messages, string fallback)
    {
        if (messages.GetArrayLength() == 0) return fallback;
        var system = messages[0].GetProperty("content").GetString();
        if (system?.Contains("Assess whether the selected verbatim quotes", StringComparison.Ordinal) == true)
            return "{\"supported\":true}";
        var content = messages[messages.GetArrayLength() - 1].GetProperty("content").GetString();
        if (string.IsNullOrWhiteSpace(content)) return fallback;
        try
        {
            using var payload = JsonDocument.Parse(content);
            if (!payload.RootElement.TryGetProperty("retrievedDocuments", out var documents)) return fallback;
            var citations = new List<object>();
            foreach (var document in documents.EnumerateArray())
            {
                if (!document.TryGetProperty("chunkId", out var id) || id.ValueKind != JsonValueKind.String ||
                    !document.TryGetProperty("text", out var text) || string.IsNullOrWhiteSpace(text.GetString())) continue;
                citations.Add(new { chunkId = id.GetString(), quote = text.GetString() });
            }
            if (system?.Contains("Write a concise factual synthesis", StringComparison.Ordinal) == true)
            {
                var first = documents.EnumerateArray().FirstOrDefault();
                var text = first.ValueKind == JsonValueKind.Object && first.TryGetProperty("text", out var excerpt) ? excerpt.GetString() ?? "" : "";
                return JsonSerializer.Serialize(new { text, conflict = false, citations });
            }
            return JsonSerializer.Serialize(new { conflict = false, citations });
        }
        catch (JsonException) { return fallback; }
    }
}
