using System.Text;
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
        await foreach (var response in client.GenerateAsync(new GenerateRequest
        {
            Model = options.Model,
            Prompt = prompt,
            Stream = false,
            KeepAlive = runtime.KeepAlive,
            Options = Options(options)
        }, token))
            if (response?.Response is not null) result.Append(response.Response);
        return result.ToString();
    }

    public async Task<string> ChatAsync(IReadOnlyList<ConversationTurn> messages, TextGenerationOptions options, CancellationToken token)
    {
        var result = new StringBuilder();
        await foreach (var response in client.ChatAsync(new ChatRequest
        {
            Model = options.Model,
            Messages = messages.Select(message => new Message(new ChatRole(message.Role), message.Content)).ToArray(),
            Stream = false,
            KeepAlive = runtime.KeepAlive,
            Options = Options(options)
        }, token))
        {
            if (response?.Message?.ToolCalls?.Any() == true) throw new InvalidOperationException("External tools are unavailable.");
            if (!string.IsNullOrEmpty(response?.Message?.Content)) result.Append(response.Message.Content);
        }
        return result.ToString();
    }

    private RequestOptions Options(TextGenerationOptions options) => new()
    {
        NumGpu = runtime.GpuLayers,
        NumCtx = options.ContextTokens,
        Temperature = (float?)options.Temperature,
        NumPredict = options.MaxOutputTokens
    };
}
