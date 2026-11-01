using Microsoft.AspNetCore.Identity;
using doc_reader.Application.Contracts;
using doc_reader.Application.Models;
using doc_reader.Domain.Entities;

namespace doc_reader.Infrastructure.Authentication;

public sealed class UserPasswordHasher : IUserPasswordHasher
{
    private readonly PasswordHasher<AppUser> _hasher = new();
    private static readonly AppUser Dummy = CreateDummy();

    private static AppUser CreateDummy()
    {
        var user = new AppUser();
        user.PasswordHash = new PasswordHasher<AppUser>().HashPassword(user,
            Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)));
        return user;
    }

    public void VerifyDummy(string password) => _hasher.VerifyHashedPassword(Dummy, Dummy.PasswordHash, password);

    public string Hash(AppUser user, string password) => _hasher.HashPassword(user, password);

    public PasswordCheckResult Verify(AppUser user, string password) =>
        _hasher.VerifyHashedPassword(user, user.PasswordHash, password) switch
        {
            PasswordVerificationResult.Failed => PasswordCheckResult.Failed,
            PasswordVerificationResult.SuccessRehashNeeded => PasswordCheckResult.RehashNeeded,
            _ => PasswordCheckResult.Success
        };
}
