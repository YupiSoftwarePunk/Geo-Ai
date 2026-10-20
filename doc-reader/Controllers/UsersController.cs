using doc_reader.Contracts;
using doc_reader.Data;
using doc_reader.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using System.Security.Claims;

namespace doc_reader.Controllers;

[ApiController, Authorize(Roles = "admin"), Route("api/users")]
public sealed class UsersController(ChatDbContext database, AccountService accounts) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<UserResponse>>> List(CancellationToken cancellationToken) =>
        Ok(await database.Users.AsNoTracking().OrderBy(user => user.CreatedAtUtc)
            .Select(user => new UserResponse(user.Id, user.Username, user.Role, user.CreatedAtUtc))
            .ToListAsync(cancellationToken));

    [HttpPost]
    public async Task<ActionResult<UserResponse>> Create(CreateUserRequest request, CancellationToken cancellationToken)
    {
        var user = accounts.CreateUser(request.Username, request.Password, request.Role);
        try { await database.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return Conflict(new { error = "Такой логин уже существует." });
        }
        return StatusCode(StatusCodes.Status201Created, AccountService.ToResponse(user));
    }

    [HttpGet("{userId:guid}/chats")]
    public async Task<ActionResult<IReadOnlyList<ChatSummaryResponse>>> GetChats(
        Guid userId, CancellationToken cancellationToken)
    {
        if (!await database.Users.AnyAsync(user => user.Id == userId, cancellationToken))
            return NotFound();

        return Ok(await database.Chats.AsNoTracking()
            .Where(chat => chat.UserId == userId)
            .OrderByDescending(chat => chat.UpdatedAtUtc)
            .ThenBy(chat => chat.Id)
            .Select(chat => new ChatSummaryResponse(
                chat.Id, chat.Title, chat.CreatedAtUtc, chat.UpdatedAtUtc, chat.Messages.Count))
            .ToListAsync(cancellationToken));
    }

    [HttpGet("{userId:guid}/chats/{chatId:guid}/messages")]
    public async Task<ActionResult<IReadOnlyList<ChatMessageResponse>>> GetMessages(
        Guid userId, Guid chatId, [FromQuery] long? beforeMessageId,
        [FromQuery] int limit = 50, CancellationToken cancellationToken = default)
    {
        if (!await database.Chats.AnyAsync(chat => chat.Id == chatId && chat.UserId == userId, cancellationToken))
            return NotFound();

        var query = database.ChatMessages.AsNoTracking().Where(message => message.ChatId == chatId);
        if (beforeMessageId.HasValue)
            query = query.Where(message => message.Id < beforeMessageId.Value);

        var messages = await query.OrderByDescending(message => message.Id)
            .Take(Math.Clamp(limit, 1, 100)).ToListAsync(cancellationToken);
        messages.Reverse();
        return Ok(messages.Select(ChatService.ToResponse).ToArray());
    }

    [HttpDelete("{userId:guid}")]
    public async Task<IActionResult> Delete(Guid userId, CancellationToken cancellationToken)
    {
        if (Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var currentUserId) && userId == currentUserId)
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "Нельзя удалить собственный аккаунт." });

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        // Serialize account deletion so concurrent requests cannot remove both
        // of the final administrators. Lock the user row against new chat FKs.
        await database.Database.ExecuteSqlRawAsync("LOCK TABLE users IN SHARE ROW EXCLUSIVE MODE", cancellationToken);
        var user = await database.Users.FromSqlInterpolated($"SELECT * FROM users WHERE \"Id\" = {userId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);
        if (user is null) return NotFound();
        if (user.Role == "admin" && !await database.Users.AnyAsync(other => other.Role == "admin" && other.Id != userId, cancellationToken))
            return Conflict(new { error = "Нельзя удалить последнего администратора. Сначала создайте другого администратора." });

        // Messages cascade from chats; sessions cascade from users.
        await database.Chats.Where(chat => chat.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        database.Users.Remove(user);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return NoContent();
    }
}
