namespace doc_reader.Application.DTO.Administration;

// Current API roles remain user/admin. Additional role IDs require a later RBAC implementation.
public sealed record RoleResponse(string Id, string Name, string Description);
public sealed record SetUserRoleRequest(string RoleId);

public sealed record AuditEventResponse(
    Guid Id,
    Guid? ActorUserId,
    string Action,
    string EntityType,
    string EntityId,
    DateTimeOffset OccurredAtUtc,
    string? RequestId);
