using doc_reader.Domain.Authorization;

namespace doc_reader.Application.Authorization;

public static class Permissions
{
    public const string UseOwnChats = "chats.use_own";
    public const string ReadAssignedDocuments = "documents.read_assigned";
    public const string UseAssignedAgents = "agents.use_assigned";
    public const string ManageUsers = "users.manage";
    public const string ManageAgents = "agents.manage";
    public const string ManageSettings = "settings.manage";
    public const string ManageAssignedKnowledge = "knowledge.manage_assigned";
    public const string ReadAssignedAudit = "audit.read_assigned";

    // A capability never grants access to an individual document, source, agent or audit event.
    // Resource assignments must be checked separately by the corresponding application service.
    public static bool Allows(string? role, string permission) => permission switch
    {
        UseOwnChats or ReadAssignedDocuments or UseAssignedAgents => role is SystemRoles.User or SystemRoles.DepartmentHead or SystemRoles.KnowledgeAdmin or SystemRoles.SystemAdmin,
        ManageUsers or ManageAgents or ManageSettings => role == SystemRoles.SystemAdmin,
        ManageAssignedKnowledge => role is SystemRoles.KnowledgeAdmin or SystemRoles.SystemAdmin,
        ReadAssignedAudit => role is SystemRoles.Auditor or SystemRoles.SystemAdmin,
        _ => false
    };
}
