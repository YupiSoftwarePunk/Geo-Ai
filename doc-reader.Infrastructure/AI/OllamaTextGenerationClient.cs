using System.Text;
using System.Text.Json;
using System.Runtime.CompilerServices;
using OllamaSharp.Models.Exceptions;
using doc_reader.Application.Contracts;
using doc_reader.Application.Models;
using doc_reader.Infrastructure.Configuration;
using OllamaSharp;
using OllamaSharp.Models;
using OllamaSharp.Models.Chat;

namespace doc_reader.Infrastructure.AI;

internal sealed class OllamaTextGenerationClient(OllamaApiClient client, ModelOptions runtime) : ITextGenerationClient
{
    public async Task<string> GenerateAsync(string prompt, TextGenerationOptions options, CancellationToken token)
    {
        var result = new StringBuilder();
        var completed = false;
        await foreach (var response in SafeResponses(client.GenerateAsync(new GenerateRequest
        {
            Model = options.Model,
            Prompt = prompt,
            Stream = false,
            Think = runtime.Think,
            KeepAlive = runtime.KeepAlive,
            Options = Options(options)
        }, token), token))
        {
            if (response?.Done == true) completed = true;
            if (response?.Response is not null) result.Append(response.Response);
        }
        if (!completed) throw new InvalidOperationException("The model stream ended before completion.");
        return RequireAnswer(result.ToString());
    }

    public async Task<string> ChatAsync(IReadOnlyList<ConversationTurn> messages, TextGenerationOptions options, CancellationToken token,
        Func<string, CancellationToken, Task>? onDelta = null)
    {
        var result = new StringBuilder();
        var completed = false;
        await foreach (var response in SafeResponses(client.ChatAsync(new ChatRequest
        {
            Model = options.Model,
            Messages = messages.Select(message => new Message(new ChatRole(message.Role), message.Content)).ToArray(),
            Format = options.JsonSchema is not null ? System.Text.Json.Nodes.JsonNode.Parse(options.JsonSchema) : options.JsonOutput ? "json" : null,
            Stream = onDelta is not null,
            Think = runtime.Think,
            KeepAlive = runtime.KeepAlive,
            Options = Options(options)
        }, token), token))
        {
            if (response?.Done == true) completed = true;
            ToolInvocationPolicy.RejectIfRequested(response?.Message?.ToolCalls?.Any() == true);
            if (!string.IsNullOrEmpty(response?.Message?.Content))
            {
                result.Append(response.Message.Content);
                if (onDelta is not null) await onDelta(response.Message.Content, token);
            }
        }
        if (!completed) throw new InvalidOperationException("The model stream ended before completion.");
        return RequireAnswer(result.ToString());
    }

    private static string RequireAnswer(string answer) => !string.IsNullOrWhiteSpace(answer)
        ? answer : throw new InvalidOperationException("The model completed without an answer.");

    private static async IAsyncEnumerable<T> SafeResponses<T>(IAsyncEnumerable<T> responses, [EnumeratorCancellation] CancellationToken token)
    {
        await using var enumerator = responses.GetAsyncEnumerator(token);
        while (true)
        {
            bool next;
            try { next = await enumerator.MoveNextAsync(); }
            catch (HttpRequestException exception) { throw new HttpRequestException("Local inference request failed.", null, exception.StatusCode); }
            catch (Exception exception) when (exception is OllamaException or ResponseError or JsonException or IOException)
            { throw new InvalidOperationException("Invalid local inference response."); }
            if (!next) yield break;
            // Access checks and callbacks execute outside the transport catch boundary.
            yield return enumerator.Current;
        }
    }

    private RequestOptions Options(TextGenerationOptions options) => new()
    {
        NumGpu = runtime.GpuLayers,
        NumCtx = options.ContextTokens,
        Temperature = (float?)options.Temperature,
        NumPredict = options.MaxOutputTokens
    };
}
