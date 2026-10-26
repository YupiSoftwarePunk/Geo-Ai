using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using Xunit;

namespace doc_reader.Tests;

internal static class HttpContractSchema
{
    internal static JsonSchema BuildSchema(JsonNode document, JsonNode schema)
    {
        var root = new JsonObject
        {
            ["$schema"] = "https://json-schema.org/draft/2020-12/schema",
            ["$defs"] = document["components"]!["schemas"]!.DeepClone(),
            ["allOf"] = new JsonArray(schema.DeepClone())
        };
        var json = root.ToJsonString().Replace("#/components/schemas/", "#/$defs/", StringComparison.Ordinal);
        using var parsed = JsonDocument.Parse(json);
        return JsonSchema.Build(parsed.RootElement.Clone(), new BuildOptions { Dialect = Dialect.Draft202012 });
    }

    internal static bool IsValid(JsonSchema schema, JsonNode? payload) => schema.Evaluate(JsonSerializer.SerializeToElement(payload)).IsValid;
    internal static void AssertValid(JsonSchema schema, JsonNode? payload) => Assert.True(IsValid(schema, payload), payload?.ToJsonString());
}
