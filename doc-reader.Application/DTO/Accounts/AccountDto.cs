using System.ComponentModel.DataAnnotations;
using doc_reader.Domain.Authorization;

namespace doc_reader.Application.DTO.Accounts;

public sealed record LoginRequest(
    [Required, StringLength(100)] string Username,
    [Required, StringLength(128)] string Password)
{
    public override string ToString() => "LoginRequest { Credentials = [redacted] }";
}

public sealed record CreateUserRequest(
    [Required, RegularExpression(@"\A[a-zA-Z0-9_.-]{3,100}\z")] string Username,
    [Required, StringLength(128, MinimumLength = 12)] string Password,
    [Required, RegularExpression(SystemRoles.Pattern)] string Role = SystemRoles.User)
{
    public override string ToString() => "CreateUserRequest { Credentials = [redacted] }";
}

public sealed record UserResponse(Guid Id, string Username, string Role, DateTime CreatedAtUtc);
