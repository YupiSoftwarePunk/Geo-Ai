using Microsoft.AspNetCore.Identity;
using doc_reader.Application.Contracts;
using doc_reader.Application.Models;
using doc_reader.Domain.Entities;

namespace doc_reader.Infrastructure.Authentication;

public sealed class UserPasswordHasher : IUserPasswordHasher
{
    private readonly PasswordHasher<AppUser> _hasher = new();

    public string Hash(AppUser user, string password) => _hasher.HashPassword(user, password);

    public PasswordCheckResult Verify(AppUser user, string password) =>
        _hasher.VerifyHashedPassword(user, user.PasswordHash, password) switch
        {
            PasswordVerificationResult.Failed => PasswordCheckResult.Failed,
            PasswordVerificationResult.SuccessRehashNeeded => PasswordCheckResult.RehashNeeded,
            _ => PasswordCheckResult.Success
        };
}
