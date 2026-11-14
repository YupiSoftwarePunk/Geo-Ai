using System.ComponentModel.DataAnnotations;

namespace doc_reader.Application.DTO.Administration;

// Null removes the persisted override and restores the corresponding server default.
public sealed record SystemSettingsResponse(long? MaxFileSizeBytes, int? ModelTimeoutSeconds, int? MaxConcurrentJobs);
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveSystemSettingsRequest(
    [property: System.Text.Json.Serialization.JsonRequired][Range(1, long.MaxValue)] long? MaxFileSizeBytes,
    [property: System.Text.Json.Serialization.JsonRequired][Range(1, int.MaxValue / 1000)] int? ModelTimeoutSeconds,
    [property: System.Text.Json.Serialization.JsonRequired][Range(1, int.MaxValue)] int? MaxConcurrentJobs);
public sealed record SystemStatusResponse(string Backend, string Model, string Postgres, string Qdrant, int? QueuedJobs, int? ProcessingJobs)
{
    public string Queue { get; init; } = "unknown";
}
