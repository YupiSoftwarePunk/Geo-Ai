using System.Text.Json;
using System.Text.Json.Serialization;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;

namespace doc_reader.Application.Services;

internal sealed class SamplingAnalysisToolHandler(SamplingAnalysisService sampling, IAgentMessageStore agents, IAgentDocumentStore documents) : IToolHandler
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    public string Name => "sampling_analysis";

    public async Task<JsonElement> ExecuteAsync(JsonElement arguments, ToolExecutionContext context, CancellationToken token)
    {
        if (arguments.ValueKind != JsonValueKind.Object) throw new ArgumentException("Invalid analysis request.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (arguments.EnumerateObject().Any(property => !names.Add(property.Name))) throw new ArgumentException("Duplicate analysis fields.");
        SamplingAnalysisRequest request;
        try { request = arguments.Deserialize<SamplingAnalysisRequest>(Json) ?? throw new JsonException(); }
        catch (JsonException) { throw new ArgumentException("Invalid analysis request."); }
        var conversation = await agents.FindExecutableAsync(context.UserId, context.ChatId, token) ?? throw new ResourceAccessDeniedException();
        await documents.EnsureReadableAsync(context.UserId, conversation.Version.Id, [request.DocumentId], token);
        var result = await sampling.AnalyzeAsync(context.UserId, request, token);
        await documents.EnsureReadableAsync(context.UserId, conversation.Version.Id, [request.DocumentId], token);
        return JsonSerializer.SerializeToElement(result, Json);
    }
}
