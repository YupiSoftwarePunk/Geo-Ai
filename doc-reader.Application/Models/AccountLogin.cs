using doc_reader.Application.DTO.Accounts;

namespace doc_reader.Application.Models;

public sealed record AccountLogin(UserResponse User, Guid SessionId, DateTime ExpiresAtUtc)
{
    public override string ToString() => "AccountLogin { Session = [redacted] }";
}
