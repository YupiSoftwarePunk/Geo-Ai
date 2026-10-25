using System.Security.Claims;
using doc_reader.Services.Abstractions;

namespace doc_reader.Infrastructure.Authentication;

public sealed class HttpCurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    public Guid UserId => Read(ClaimTypes.NameIdentifier);
    public Guid SessionId => Read("session_id");
    private Guid Read(string claim) => Guid.TryParse(accessor.HttpContext?.User.FindFirstValue(claim), out var id)
        ? id : throw new UnauthorizedAccessException("A signed-in account is required.");
}
