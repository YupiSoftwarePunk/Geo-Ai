using doc_reader.Domain.Entities;
using doc_reader.Application.Models;

namespace doc_reader.Application.Contracts;

public interface IUserPasswordHasher
{
    string Hash(AppUser user, string password);
    PasswordCheckResult Verify(AppUser user, string password);
    void VerifyDummy(string password);
}
