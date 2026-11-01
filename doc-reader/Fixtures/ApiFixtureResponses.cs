using System.Text.Json.Nodes;
using doc_reader.Api.Errors;
using Microsoft.AspNetCore.Mvc;

namespace doc_reader.Api.Fixtures;

// HTTP-only presentation adapter. It never reads or writes domain data.
public sealed class ApiFixtureResponses(ApiFixtureOptions options)
{
    private static readonly IReadOnlyDictionary<string, JsonNode> Scenarios = Load();

    public static IEnumerable<int> StatusCodes(string operationId) => Scenarios.Values
        .Where(scenario => scenario["operationId"]!.GetValue<string>() == operationId)
        .Select(scenario => scenario["response"]!["status"]!.GetValue<int>()).Distinct();

    public IActionResult Respond(HttpContext context)
    {
        context.Response.Headers["X-API-Implementation"] = options.Enabled ? "fixture" : "stub";
        if (!options.Enabled) return ApiErrors.ToResult(context, ApiErrors.NotImplemented);
        var endpoint = context.GetEndpoint()!.Metadata.GetMetadata<FixtureEndpointAttribute>()!;
        var operation = endpoint.OperationId;
        var selected = context.Request.Headers["X-Fixture-Scenario"].ToString();
        if (selected.Length == 0)
        {
            selected = operation + ".success";
            if (context.Request.Query.ContainsKey("beforeMessageId") ||
                int.TryParse(context.Request.Query["offset"], out var offset) && offset > 0)
                selected = Scenarios.ContainsKey(operation + ".last-page") ? operation + ".last-page" :
                    Scenarios.ContainsKey(operation + ".empty") ? operation + ".empty" : selected;
        }
        if (!Scenarios.TryGetValue(selected, out var scenario) || scenario["operationId"]!.GetValue<string>() != operation)
            return ApiErrors.ToResult(context, ApiErrors.InvalidRequest);

        context.Response.Headers["X-Fixture-Scenario"] = selected;
        var stored = scenario["response"]!;
        var status = stored["status"]!.GetValue<int>();
        foreach (var header in stored["headers"]!.AsObject())
        {
            // Only contract headers are replayed. Cookies and correlation belong to the current real request.
            if (header.Key.StartsWith("X-Page-", StringComparison.OrdinalIgnoreCase) ||
                header.Key is "X-Has-More" or "X-Next-Offset" or "X-Next-Cursor")
                context.Response.Headers[header.Key] = header.Value!.GetValue<string>();
        }
        if (status == 204) return new NoContentResult();
        var body = stored["body"]?.DeepClone();
        if (endpoint.Download && status < 400)
            return new FileContentResult(System.Text.Encoding.UTF8.GetBytes(body!.GetValue<string>()), "text/plain")
            { FileDownloadName = "fixture.txt" };
        if (body is JsonObject problem && status >= 400) problem["requestId"] = context.TraceIdentifier;
        if (stored["headers"]!["Location"] is not null)
            context.Response.Headers.Location = stored["headers"]!["Location"]!.GetValue<string>();
        return new ObjectResult(body)
        {
            StatusCode = status,
            ContentTypes = { status >= 400 ? "application/problem+json" : "application/json" }
        };
    }

    private static IReadOnlyDictionary<string, JsonNode> Load()
    {
        var scenarios = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
        foreach (var name in new[] { "planned-api.json", "management-api.json" })
        {
            using var stream = typeof(ApiFixtureResponses).Assembly.GetManifestResourceStream("Fixtures." + name)
                ?? throw new InvalidOperationException("API fixture resource is missing: " + name);
            var document = JsonNode.Parse(stream)!;
            foreach (var scenario in document["scenarios"]!.AsArray())
                scenarios.Add(scenario!["id"]!.GetValue<string>(), scenario);
        }
        return scenarios;
    }
}
