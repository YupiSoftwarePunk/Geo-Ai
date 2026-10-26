using doc_reader.Application.DTO.Errors;

namespace doc_reader.Application.DTO.Diagnostics;

public sealed record HealthResponse(
    string Status,
    string RequestId,
    IReadOnlyDictionary<string, DependencyHealthResponse> Results);
