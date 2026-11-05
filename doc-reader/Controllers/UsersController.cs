using doc_reader.Api.Pagination;
using doc_reader.Application.Authorization;
using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.DTO.Validation;
using doc_reader.Api.Errors;
using doc_reader.Application.DTO.Chats;
using doc_reader.Application.DTO.Accounts;
using doc_reader.Application.DTO.Errors;
using doc_reader.Application.Models;
using doc_reader.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.ComponentModel.DataAnnotations;

namespace doc_reader.Api.Controllers;

[ApiController, Authorize(Policy = Permissions.ManageUsers), Route("api/users")]
public sealed class UsersController(AccountService accounts) : ControllerBase
{
    [HttpGet]
    [EndpointSummary("Получить страницу пользователей с поиском по логину")]
    public async Task<ActionResult<IReadOnlyList<UserResponse>>> List([FromQuery(Name = "")] ListPageRequest page,
        [FromQuery, RegularExpression(@"\A[^\x00]*\z", ErrorMessage = "Недопустимый символ в строке поиска.")] string? search, CancellationToken cancellationToken)
    {
        var result = await accounts.ListAsync(page, cancellationToken, search);
        Response.SetPage(result);
        return Ok(result.Items);
    }

    [HttpPost]
    [EndpointSummary("Создать пользователя")]
    [ProducesResponseType<UserResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<UserResponse>> Create(CreateUserRequest request, CancellationToken cancellationToken)
    {
        var user = await accounts.CreateAsync(request.Username, request.Password, request.Role, HttpContext.TraceIdentifier, cancellationToken);
        return user is null ? ApiErrors.ToResult(HttpContext, ApiErrors.UsernameAlreadyExists) : StatusCode(StatusCodes.Status201Created, user);
    }

    [HttpGet("{userId}/chats")]
    [EndpointSummary("Получить страницу диалогов пользователя")]
    [ProducesResponseType<IReadOnlyList<ChatSummaryResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<ChatSummaryResponse>>> GetChats([NotEmptyGuid] Guid userId, [FromQuery(Name = "")] ListPageRequest page, CancellationToken cancellationToken)
    {
        var chats = await accounts.GetChatsAsync(userId, page, cancellationToken);
        if (chats is null) return ApiErrors.ToResult(HttpContext, ApiErrors.UserNotFound);
        Response.SetPage(chats);
        return Ok(chats.Items);
    }

    [HttpGet("{userId}/chats/{chatId}/messages")]
    [EndpointSummary("Получить страницу истории диалога пользователя")]
    [ProducesResponseType<IReadOnlyList<ChatMessageResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<ChatMessageResponse>>> GetMessages(
        [NotEmptyGuid] Guid userId, [NotEmptyGuid] Guid chatId, [FromQuery(Name = "")] MessagePageRequest page, CancellationToken cancellationToken)
    {
        var messages = await accounts.GetMessagesAsync(userId, chatId, page, cancellationToken);
        if (messages is null) return ApiErrors.ToResult(HttpContext, ApiErrors.ChatNotFound);
        Response.SetPage(messages);
        return Ok(messages.Items);
    }

    [HttpDelete("{userId}")]
    [EndpointSummary("Удалить пользователя")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete([NotEmptyGuid] Guid userId, CancellationToken cancellationToken) =>
        await accounts.DeleteAsync(userId, HttpContext.TraceIdentifier, cancellationToken) switch
        {
            DeleteAccountResult.Deleted => NoContent(),
            DeleteAccountResult.NotFound => ApiErrors.ToResult(HttpContext, ApiErrors.UserNotFound),
            DeleteAccountResult.OwnAccount => ApiErrors.ToResult(HttpContext, ApiErrors.OwnAccountDeletion),
            DeleteAccountResult.LastAdministrator => ApiErrors.ToResult(HttpContext, ApiErrors.LastAdministrator),
            DeleteAccountResult.OwnedDocuments => ApiErrors.ToResult(HttpContext, ApiErrors.UserOwnsDocuments),
            DeleteAccountResult.AuthoredConfiguration => ApiErrors.ToResult(HttpContext, ApiErrors.UserHasConfigurationHistory),
            _ => throw new InvalidOperationException("Unknown account deletion result.")
        };
}
