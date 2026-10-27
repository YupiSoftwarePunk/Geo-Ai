namespace doc_reader.Domain.Authorization;

public static class SystemRoles
{
    public const string User = "user";
    public const string DepartmentHead = "department_head";
    public const string KnowledgeAdmin = "knowledge_admin";
    public const string SystemAdmin = "admin";
    public const string Auditor = "auditor";
    public const string Pattern = @"\A(user|department_head|knowledge_admin|admin|auditor)\z";

    public static IReadOnlyList<string> All { get; } = Array.AsReadOnly(new[] { User, DepartmentHead, KnowledgeAdmin, SystemAdmin, Auditor });
    public static bool IsKnown(string? role) => role is not null && All.Contains(role, StringComparer.Ordinal);
}
