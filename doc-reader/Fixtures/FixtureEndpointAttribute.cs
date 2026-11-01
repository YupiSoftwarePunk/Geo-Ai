namespace doc_reader.Api.Fixtures;

// Marks an explicitly registered MVC action whose business implementation is still pending.
[AttributeUsage(AttributeTargets.Method)]
public sealed class FixtureEndpointAttribute(string operationId) : Attribute
{
    public string OperationId { get; } = operationId;
    public bool Download { get; set; }
}

public sealed record ApiFixtureOptions(bool Enabled);
