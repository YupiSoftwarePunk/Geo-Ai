using doc_reader.Api.Errors;
using doc_reader.Application.DTO.Chats;
using doc_reader.Application.DTO.Accounts;
using doc_reader.Application.Models;
using doc_reader.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace doc_reader.Api.Controllers;

[ApiController, Authorize(Roles = "admin"), Route("api/users")]
public sealed class UsersController(AccountService accounts) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<UserResponse>>> List(CancellationToken cancellationToken) =>
        Ok(await accounts.ListAsync(cancellationToken));

    [HttpPost]
    public async Task<ActionResult<UserResponse>> Create(CreateUserRequest request, CancellationToken cancellationToken)
    {
        var user = await accounts.CreateAsync(request.Username, request.Password, request.Role, cancellationToken);
        return user is null ? ApiErrors.ToResult(HttpContext, ApiErrors.UsernameAlreadyExists) : StatusCode(StatusCodes.Status201Created, user);
    }

    [HttpGet("{userId:guid}/chats")]
    public async Task<ActionResult<IReadOnlyList<ChatSummaryResponse>>> GetChats(Guid userId, CancellationToken cancellationToken)
    {
        var chats = await accounts.GetChatsAsync(userId, cancellationToken);
        return chats is null ? ApiErrors.ToResult(HttpContext, ApiErrors.UserNotFound) : Ok(chats);
    }

    [HttpGet("{userId:guid}/chats/{chatId:guid}/messages")]
    public async Task<ActionResult<IReadOnlyList<ChatMessageResponse>>> GetMessages(
        Guid userId, Guid chatId, [FromQuery] long? beforeMessageId, [FromQuery] int limit = 50, CancellationToken cancellationToken = default)
    {
        var messages = await accounts.GetMessagesAsync(userId, chatId, beforeMessageId, limit, cancellationToken);
        return messages is null ? ApiErrors.ToResult(HttpContext, ApiErrors.ChatNotFound) : Ok(messages);
    }

    [HttpDelete("{userId:guid}")]
    public async Task<IActionResult> Delete(Guid userId, CancellationToken cancellationToken) =>
        await accounts.DeleteAsync(userId, cancellationToken) switch
        {
            DeleteAccountResult.Deleted => NoContent(),
            DeleteAccountResult.NotFound => ApiErrors.ToResult(HttpContext, ApiErrors.UserNotFound),
            DeleteAccountResult.OwnAccount => ApiErrors.ToResult(HttpContext, ApiErrors.OwnAccountDeletion),
            DeleteAccountResult.LastAdministrator => ApiErrors.ToResult(HttpContext, ApiErrors.LastAdministrator),
            _ => throw new InvalidOperationException("Unknown account deletion result.")
        };
}
