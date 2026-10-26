using doc_reader.Api.Errors;
using doc_reader.Application.DTO.Chats;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;

namespace doc_reader.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/chats")]
public sealed class ChatsController(ChatService chats, ILogger<ChatsController> logger) : ControllerBase
{
    [HttpPost]
    [ProducesResponseType<ChatSummaryResponse>(StatusCodes.Status201Created)]
    public async Task<ActionResult<ChatSummaryResponse>> CreateChat(
        CreateChatRequest? request,
        CancellationToken cancellationToken)
    {
        var chat = await chats.CreateAsync(request?.Title, cancellationToken);
        return CreatedAtAction(nameof(GetChat), new { chatId = chat.Id }, chat);
    }

    [HttpGet]
    [ProducesResponseType<IReadOnlyList<ChatSummaryResponse>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ChatSummaryResponse>>> GetChats(CancellationToken cancellationToken)
    {
        return Ok(await chats.GetChatsAsync(cancellationToken));
    }

    [HttpGet("{chatId:guid}")]
    [ProducesResponseType<ChatDetailResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<ChatDetailResponse>> GetChat(Guid chatId, CancellationToken cancellationToken)
    {
        var chat = await chats.GetChatAsync(chatId, cancellationToken);
        return chat is null ? ApiErrors.ToResult(HttpContext, ApiErrors.ChatNotFound) : Ok(chat);
    }

    [HttpGet("{chatId:guid}/messages")]
    [ProducesResponseType<IReadOnlyList<ChatMessageResponse>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ChatMessageResponse>>> GetMessages(
        Guid chatId,
        [FromQuery] long? beforeMessageId,
        [FromQuery] int limit = 50,
        CancellationToken cancellationToken = default)
    {
        var messages = await chats.GetMessagesAsync(chatId, beforeMessageId, limit, cancellationToken);
        return messages is null ? ApiErrors.ToResult(HttpContext, ApiErrors.ChatNotFound) : Ok(messages);
    }

    [HttpPost("{chatId:guid}/messages")]
    [ProducesResponseType<ChatMessageResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<ChatMessageResponse>> SendMessage(
        Guid chatId,
        SendChatMessageRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Prompt))
        {
            return ApiErrors.ToResult(HttpContext, ApiErrors.ValidationFailed, new Dictionary<string, string[]> { ["prompt"] = ["Укажите текст сообщения."] });
        }

        try
        {
            var response = await chats.SendMessageAsync(
                chatId,
                request.Prompt,
                request.UseDocuments,
                request.ContextTokens,
                cancellationToken);
            return response is null ? ApiErrors.ToResult(HttpContext, ApiErrors.ChatNotFound) : Ok(response);
        }
        catch (NoReadableDocumentsException)
        {
            return ApiErrors.ToResult(HttpContext, ApiErrors.NoReadableDocuments, supportedExtensions: chats.SupportedExtensions);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError("Chat message generation failed with {ExceptionType} for chat {ChatId}.", exception.GetType().Name, chatId);
            return ApiErrors.ToResult(HttpContext, ApiErrors.ChatGenerationFailed);
        }
    }

    [HttpDelete("{chatId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> DeleteChat(Guid chatId, CancellationToken cancellationToken)
    {
        return await chats.DeleteAsync(chatId, cancellationToken) ? NoContent() : ApiErrors.ToResult(HttpContext, ApiErrors.ChatNotFound);
    }
}
