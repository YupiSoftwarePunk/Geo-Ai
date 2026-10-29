using System.Text.RegularExpressions;
using doc_reader.Domain.Entities;

namespace doc_reader.Application.Models;

public enum AuthenticationEventKind { LoginSucceeded, LoginFailed, AccountLocked, Logout }

public static class AuthenticationAudit
{
    public static AuditEvent Create(AuthenticationEventKind kind, Guid? accountId, DateTime occurredAtUtc, string? requestId)
    {
        requestId ??= Guid.NewGuid().ToString("N");
        if (!Regex.IsMatch(requestId, @"\A[a-zA-Z0-9_.-]{1,64}\z") || accountId == Guid.Empty)
            throw new ArgumentException("Invalid authentication audit metadata.");
        var action = kind switch
        {
            AuthenticationEventKind.LoginSucceeded => "authentication.login_succeeded",
            AuthenticationEventKind.LoginFailed => "authentication.login_failed",
            AuthenticationEventKind.AccountLocked => "authentication.account_locked",
            AuthenticationEventKind.Logout => "authentication.logout",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        return new AuditEvent
        {
            Action = action,
            EntityType = "authentication",
            EntityId = accountId?.ToString() ?? "unknown",
            // A failed attempt targets an account but does not authenticate its actor.
            ActorUserId = kind is AuthenticationEventKind.LoginSucceeded or AuthenticationEventKind.Logout ? accountId : null,
            OccurredAtUtc = occurredAtUtc,
            RequestId = requestId
        };
    }
}
