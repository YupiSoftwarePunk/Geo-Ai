using doc_reader.Application.Exceptions;
using doc_reader.Application.Authorization;
using doc_reader.Application.DTO.Chats;
using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.DTO.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using doc_reader.Application.Services;
using doc_reader.Api.Pagination;
using doc_reader.Api.Errors;
using doc_reader.Application.DTO.Errors;

namespace doc_reader.Api.Controllers;

[ApiController]
[Authorize(Policy = Permissions.UseOwnChats)]
[Route("api/agent-chats/{chatId}/messages")]
public sealed class AgentMessagesController(AgentChatService chats, AgentMessageService messages, ILogger<AgentMessagesController> logger) : ControllerBase
{
    [HttpGet]
    [EndpointSummary("Получить страницу разрешённой истории своего диалога с агентом")]
    [ProducesResponseType<IReadOnlyList<ChatMessageResponse>>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    public async Task<IActionResult> List([NotEmptyGuid] Guid chatId, [FromQuery(Name = "")] MessagePageRequest page, CancellationToken token)
    {
        var messages = await chats.GetMessagesAsync(chatId, page, token);
        if (messages is null) return ApiErrors.ToResult(HttpContext, ApiErrors.NotFound);
        Response.SetPage(messages);
        return Ok(messages.Items);
    }

    [HttpPost]
    [EndpointSummary("Отправить сообщение с закреплённой конфигурацией агента")]
    [ProducesResponseType<ChatMessageResponse>(200)]
    [ProducesResponseType<ApiErrorResponse>(404)]
    [ProducesResponseType<ApiErrorResponse>(503)]
    [ProducesResponseType<ApiErrorResponse>(409)]
    public async Task<IActionResult> Send([NotEmptyGuid] Guid chatId, SendAgentMessageRequest request, CancellationToken token)
    {
        if (!doc_reader.Api.Serialization.MessageRequestHeaders.TryRead(Request, out var key)) return ApiErrors.ToResult(HttpContext, ApiErrors.InvalidIdempotencyKey);
        try
        {
            var result = await messages.SendAsync(chatId, request.Prompt!, request.UseDocuments, token, key);
            return result is null ? ApiErrors.ToResult(HttpContext, ApiErrors.NotFound) : Ok(result);
        }
        catch (ResourceAccessDeniedException) { return ApiErrors.ToResult(HttpContext, ApiErrors.AccessDenied); }
        catch (NoReadableDocumentsException) { return ApiErrors.ToResult(HttpContext, ApiErrors.NoReadableDocuments); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            logger.LogError("Agent generation failed with {ExceptionType} for {ChatId}.", exception.GetType().Name, chatId);
            return ApiErrors.ToResult(HttpContext, ApiErrors.ForInferenceFailure(exception, ApiErrors.ChatGenerationFailed));
        }
    }
}
