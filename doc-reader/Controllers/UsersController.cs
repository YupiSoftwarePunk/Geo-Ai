using doc_reader.Contracts;
using doc_reader.Data;
using doc_reader.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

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
}
