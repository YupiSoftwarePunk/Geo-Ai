using System.Text.Json;
using doc_reader.Api.Errors;
using doc_reader.Application.Authorization;
using doc_reader.Application.DTO.Errors;
using doc_reader.Application.DTO.Chats;
using doc_reader.Application.DTO.Validation;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace doc_reader.Api.Controllers;

// The authenticated, CSRF-protected request is the user's explicit action.
// Model output is never dispatched through this endpoint by the backend.
[ApiController]
[Authorize(Policy = Permissions.UseAssignedAgents)]
[Route("api/agent-chats/{chatId}/tools")]
public sealed class AgentToolsController(ToolExecutionService tools, AgentMessageService messages) : ControllerBase
{
    public sealed record ToolRequest(bool Confirmed, JsonElement Arguments);
    public sealed record ToolResponse(JsonElement Result, ChatMessageResponse? AssistantMessage = null);

    [HttpPost("{toolName}")]
    [EndpointSummary("Выполнить подтверждённый пользователем разрешённый инструмент агента")]
    [ProducesResponseType<ToolResponse>(200)]
    [ProducesResponseType<ApiErrorResponse>(400)]
    [ProducesResponseType<ApiErrorResponse>(403)]
    [ProducesResponseType<ApiErrorResponse>(503)]
    public async Task<IActionResult> Execute([NotEmptyGuid] Guid chatId, string toolName, ToolRequest request, CancellationToken token)
    {
        try
        {
            var result = await tools.ExecuteConfirmedAsync(chatId, toolName, request.Arguments, request.Confirmed, token);
            if (toolName == "sampling_analysis")
            {
                var answer = await messages.SendSamplingResultAsync(chatId, "Представь результат подтверждённого анализа таблицы опробования и его ограничения.", result, token);
                if (answer is null) throw new ResourceAccessDeniedException();
                return Ok(new ToolResponse(result, answer));
            }
            return Ok(new ToolResponse(result));
        }
        catch (ResourceAccessDeniedException) { return ApiErrors.ToResult(HttpContext, ApiErrors.AccessDenied); }
        catch (ContextLimitExceededException) { return ApiErrors.ToResult(HttpContext, ApiErrors.ContextLimitExceeded); }
        catch (ArgumentException) { return ApiErrors.ToResult(HttpContext, toolName == "sampling_analysis" ? ApiErrors.SamplingValidationFailed : ApiErrors.ValidationFailed); }
    }
}
