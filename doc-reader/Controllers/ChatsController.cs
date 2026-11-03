using doc_reader.Api.Pagination;
using doc_reader.Application.Authorization;
using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.DTO.Validation;
using doc_reader.Api.Errors;
using doc_reader.Application.DTO.Chats;
using doc_reader.Application.DTO.Errors;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using System.Text.Json;

namespace doc_reader.Api.Controllers;

[ApiController]
[Authorize(Policy = Permissions.UseOwnChats)]
[Route("api/chats")]
public sealed class ChatsController(ChatService chats, ILogger<ChatsController> logger, LinkGenerator routes) : ControllerBase
{
    private static readonly JsonSerializerOptions StreamJson = new(JsonSerializerDefaults.Web);

    private async Task WriteStreamEventAsync(object value, CancellationToken cancellationToken)
    {
        if (!Response.HasStarted)
        {
            HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseBodyFeature>()?.DisableBuffering();
            Response.ContentType = "application/x-ndjson";
            Response.Headers.CacheControl = "no-store";
            Response.Headers["X-Accel-Buffering"] = "no";
        }
        await Response.WriteAsync(JsonSerializer.Serialize(value, StreamJson) + "\n", cancellationToken);
        await Response.Body.FlushAsync(cancellationToken);
    }
    [HttpPost]
    [EndpointSummary("Создать диалог текущего пользователя")]
    [ProducesResponseType<ChatSummaryResponse>(StatusCodes.Status201Created)]
    public async Task<ActionResult<ChatSummaryResponse>> CreateChat(
        CreateChatRequest? request,
        CancellationToken cancellationToken)
    {
        var chat = await chats.CreateAsync(request?.Title, cancellationToken);
        return CreatedAtAction(nameof(GetChat), new { chatId = chat.Id }, chat);
    }

    [HttpGet]
    [EndpointSummary("Получить страницу диалогов текущего пользователя")]
    [ProducesResponseType<IReadOnlyList<ChatSummaryResponse>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ChatSummaryResponse>>> GetChats([FromQuery(Name = "")] ListPageRequest page, CancellationToken cancellationToken)
    {
        var result = await chats.GetChatsAsync(page, cancellationToken);
        Response.SetPage(result);
        return Ok(result.Items);
    }

    [HttpGet("{chatId}")]
    [EndpointSummary("Получить свой диалог")]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ChatDetailResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<ChatDetailResponse>> GetChat([NotEmptyGuid] Guid chatId, CancellationToken cancellationToken)
    {
        var chat = await chats.GetChatAsync(chatId, cancellationToken);
        return chat is null ? ApiErrors.ToResult(HttpContext, ApiErrors.ChatNotFound) : Ok(chat);
    }

    [HttpGet("{chatId}/messages")]
    [EndpointSummary("Получить страницу истории своего диалога")]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<IReadOnlyList<ChatMessageResponse>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ChatMessageResponse>>> GetMessages(
        [NotEmptyGuid] Guid chatId, [FromQuery(Name = "")] MessagePageRequest page, CancellationToken cancellationToken)
    {
        var result = await chats.GetMessagesAsync(chatId, page, cancellationToken);
        if (result is null) return ApiErrors.ToResult(HttpContext, ApiErrors.ChatNotFound);
        Response.SetPage(result);
        return Ok(result.Items);
    }
    [HttpPost("{chatId}/messages")]
    [EndpointSummary("Отправить сообщение и получить ответ, в том числе потоком")]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status503ServiceUnavailable)]
    [ProducesResponseType<ChatMessageResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ChatMessageResponse>> SendMessage(
        [NotEmptyGuid] Guid chatId,
        SendChatMessageRequest request,
        CancellationToken cancellationToken)
    {
        var streaming = Request.GetTypedHeaders().Accept?.Any(value =>
            value.MediaType.Value == "application/x-ndjson" && value.Quality != 0) == true;
        if (!doc_reader.Api.Serialization.MessageRequestHeaders.TryRead(Request, out var key)) return ApiErrors.ToResult(HttpContext, ApiErrors.InvalidIdempotencyKey);
        try
        {
            var response = await chats.SendMessageAsync(
                chatId,
                request.Prompt!,
                request.UseDocuments,
                request.ContextTokens,
                cancellationToken,
                streaming ? (delta, token) => WriteStreamEventAsync(new { type = "delta", content = delta }, token) : null, key);
            if (streaming && response is not null)
            {
                await WriteStreamEventAsync(new { type = "completed", message = doc_reader.Api.Filters.DocumentLinksFilter.WithLinks(routes, HttpContext, response) }, cancellationToken);
                return new EmptyResult();
            }
            return response is null ? ApiErrors.ToResult(HttpContext, ApiErrors.ChatNotFound) : Ok(response);
        }
        catch (ResourceAccessDeniedException)
        {
            if (Response.HasStarted)
            {
                await WriteStreamEventAsync(new { type = "error", error = ApiErrors.Create(HttpContext, ApiErrors.AccessDenied) }, cancellationToken);
                return new EmptyResult();
            }
            return ApiErrors.ToResult(HttpContext, ApiErrors.AccessDenied);
        }
        catch (NoReadableDocumentsException)
        {
            if (Response.HasStarted)
            {
                await WriteStreamEventAsync(new { type = "error", error = ApiErrors.Create(HttpContext, ApiErrors.NoReadableDocuments, supportedExtensions: chats.SupportedExtensions) }, cancellationToken);
                return new EmptyResult();
            }
            return ApiErrors.ToResult(HttpContext, ApiErrors.NoReadableDocuments, supportedExtensions: chats.SupportedExtensions);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError("Chat message generation failed with {ExceptionType} for chat {ChatId}.", exception.GetType().Name, chatId);
            var error = ApiErrors.ForInferenceFailure(exception, ApiErrors.ChatGenerationFailed);
            if (Response.HasStarted)
            {
                await WriteStreamEventAsync(new { type = "error", error = ApiErrors.Create(HttpContext, error) }, cancellationToken);
                return new EmptyResult();
            }
            return ApiErrors.ToResult(HttpContext, error);
        }
    }

    [HttpPatch("{chatId}")]
    [EndpointSummary("Переименовать свой диалог")]
    [ProducesResponseType<ChatDetailResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ChatDetailResponse>> RenameChat([NotEmptyGuid] Guid chatId, RenameChatRequest request, CancellationToken token)
    {
        var chat = await chats.RenameAsync(chatId, request.Title, token);
        return chat is null ? ApiErrors.ToResult(HttpContext, ApiErrors.ChatNotFound) : Ok(chat);
    }

    [HttpDelete("{chatId}")]
    [EndpointSummary("Удалить свой диалог")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DeleteChat([NotEmptyGuid] Guid chatId, CancellationToken cancellationToken)
    {
        return await chats.DeleteAsync(chatId, cancellationToken) ? NoContent() : ApiErrors.ToResult(HttpContext, ApiErrors.ChatNotFound);
    }
}
