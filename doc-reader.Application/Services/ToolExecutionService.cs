using System.Text.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;

namespace doc_reader.Application.Services;

// Only a server entry point processing an explicit user confirmation may pass
// confirmed=true. Model output must never be used as confirmation.
public sealed class ToolExecutionService(ICurrentUser currentUser, IToolAccessValidator access, ToolCatalog? catalog = null,
    ISamplingContextStore? samplingContexts = null)
{
    private readonly ToolCatalog catalog = catalog ?? new ToolCatalog();

    public async Task<JsonElement> ExecuteConfirmedAsync(Guid chatId, string toolName, JsonElement arguments,
        bool confirmed, CancellationToken token)
    {
        if (!confirmed || chatId == Guid.Empty || currentUser.UserId == Guid.Empty || currentUser.SessionId == Guid.Empty ||
            string.IsNullOrEmpty(toolName) || !catalog.TryGet(toolName, out var handler)) throw new ResourceAccessDeniedException();

        await access.ValidateAsync(currentUser.UserId, currentUser.SessionId, chatId, toolName, token);
        token.ThrowIfCancellationRequested();
        var result = await handler.ExecuteAsync(arguments, new(currentUser.UserId, chatId), token);
        await access.ValidateAsync(currentUser.UserId, currentUser.SessionId, chatId, toolName, token);
        if (toolName == "sampling_analysis")
        {
            var criteria = result.GetProperty("criteria");
            var documentId = criteria.GetProperty("documentId").GetGuid();
            var hash = criteria.GetProperty("contentHash").GetString() ?? throw new InvalidOperationException("Invalid sampling result.");
            var extractionKey = result.TryGetProperty("extractionKey", out var key) && key.ValueKind == JsonValueKind.String ? key.GetString() : null;
            await (samplingContexts ?? throw new InvalidOperationException("Sampling context storage is not configured."))
                .SaveAsync(currentUser.UserId, chatId, new(documentId, hash, extractionKey, result), token);
            await access.ValidateAsync(currentUser.UserId, currentUser.SessionId, chatId, toolName, token);
        }
        return result;
    }
}
