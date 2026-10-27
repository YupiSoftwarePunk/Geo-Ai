using System.Text.Json.Serialization;

namespace doc_reader.Application.DTO.Errors;

public sealed record ApiErrorResponse(
    string Type,
    string Title,
    int Status,
    string Code,
    string RequestId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string[]>? Errors = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? SupportedExtensions = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? HealthStatus = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, DependencyHealthResponse>? Results = null);

public sealed record DependencyHealthResponse(string Status);
