namespace doc_reader.Application.DTO.Administration;

public sealed record SetAuditAccessRequest([System.ComponentModel.DataAnnotations.Required] doc_reader.Application.DTO.Agents.AccessPolicy Access)
{
    public doc_reader.Application.DTO.Agents.AccessPolicy? ExpectedAccess { get; init; }
}

// Role IDs are defined by SystemRoles; resource assignments are separate from role membership.
public sealed record RoleResponse(string Id, string Name, string Description);
public sealed record SetUserRoleRequest([System.ComponentModel.DataAnnotations.Required,
    System.ComponentModel.DataAnnotations.RegularExpression(doc_reader.Domain.Authorization.SystemRoles.Pattern)] string RoleId)
{
    [System.ComponentModel.DataAnnotations.MinLength(1)]
    [System.ComponentModel.DataAnnotations.RegularExpression(doc_reader.Domain.Authorization.SystemRoles.Pattern)]
    public string? ExpectedRoleId { get; init; }
}

public sealed record AuditEventResponse(
    Guid Id,
    Guid? ActorUserId,
    string Action,
    string EntityType,
    string EntityId,
    DateTimeOffset OccurredAtUtc,
    string? RequestId);
