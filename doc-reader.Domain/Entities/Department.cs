namespace doc_reader.Domain.Entities;

public sealed class Department
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
}

public sealed class UserDepartment
{
    public Guid UserId { get; set; }
    public Guid DepartmentId { get; set; }
}

public sealed class AgentDepartment
{
    public Guid AgentId { get; set; }
    public Guid DepartmentId { get; set; }
}

public sealed class KnowledgeSourceDepartment
{
    public Guid KnowledgeSourceId { get; set; }
    public Guid DepartmentId { get; set; }
}

public sealed class DocumentDepartment
{
    public Guid DocumentId { get; set; }
    public Guid DepartmentId { get; set; }
}

public sealed class DepartmentSharedAgent
{
    public Guid AgentId { get; set; }
}

public sealed class DepartmentSharedSource
{
    public Guid KnowledgeSourceId { get; set; }
}

public sealed class DepartmentSharedDocument
{
    public Guid DocumentId { get; set; }
}
