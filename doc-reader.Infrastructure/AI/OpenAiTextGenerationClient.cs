using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using doc_reader.Application.Contracts;
using doc_reader.Application.Models;

namespace doc_reader.Infrastructure.AI;

internal sealed class OpenAiTextGenerationClient(HttpClient http, int contextLength) : ITextGenerationClient
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    public Task<string> GenerateAsync(string prompt, TextGenerationOptions options, CancellationToken token) => ChatAsync([new("user", prompt)], options, token);
    public async Task<string> ChatAsync(IReadOnlyList<ConversationTurn> messages, TextGenerationOptions options, CancellationToken token,
        Func<string, CancellationToken, Task>? onDelta = null)
    {
        if (string.IsNullOrWhiteSpace(options.Model) || options.ContextTokens <= 0 || options.ContextTokens > contextLength || options.MaxOutputTokens is <= 0 ||
            options.MaxOutputTokens > options.ContextTokens || options.Temperature is double t && (!double.IsFinite(t) || t < 0) ||
            messages.Count == 0 || messages.Any(m => m.Role is not ("system" or "user" or "assistant") || m.Content is null))
            throw new InvalidOperationException("Unsupported local inference parameters.");
        try
        {
            using var schema = options.JsonSchema is null ? null : JsonDocument.Parse(options.JsonSchema);
            object? responseFormat = schema is not null
                ? new { type = "json_schema", json_schema = new { name = "rag_response", strict = true, schema = schema.RootElement } }
                : options.JsonOutput ? new { type = "json_object" } : null;
            using var content = JsonContent.Create(new
            {
                model = options.Model,
                messages,
                stream = false,
                temperature = options.Temperature,
                max_tokens = options.MaxOutputTokens,
                response_format = responseFormat
            }, options: Json);
            using var response = await http.PostAsync("chat/completions", content, token);
            if (!response.IsSuccessStatusCode) throw new HttpRequestException("Local inference request failed.", null, response.StatusCode);
            using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(token), cancellationToken: token);
            var choices = body.RootElement.GetProperty("choices");
            if (choices.GetArrayLength() != 1) throw InvalidResponse();
            var choice = choices[0]; var message = choice.GetProperty("message");
            ToolInvocationPolicy.RejectIfRequested(
                message.TryGetProperty("tool_calls", out var tools) && tools.ValueKind != JsonValueKind.Null &&
                    (tools.ValueKind != JsonValueKind.Array || tools.GetArrayLength() != 0) ||
                message.TryGetProperty("function_call", out var function) && function.ValueKind != JsonValueKind.Null);
            if (choice.GetProperty("finish_reason").GetString() != "stop" || message.GetProperty("role").GetString() != "assistant" ||
                message.TryGetProperty("refusal", out var refusal) && refusal.ValueKind != JsonValueKind.Null && !string.IsNullOrEmpty(refusal.GetString())) throw InvalidResponse();
            var answer = message.GetProperty("content").GetString();
            if (string.IsNullOrWhiteSpace(answer)) throw InvalidResponse();
            if (onDelta is not null) await onDelta(answer, token);
            return answer;
        }
        catch (HttpRequestException exception) { throw new HttpRequestException("Local inference request failed.", null, exception.StatusCode); }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
        { throw InvalidResponse(); }
    }
    private static InvalidOperationException InvalidResponse() => new("Invalid local inference response.");
}
