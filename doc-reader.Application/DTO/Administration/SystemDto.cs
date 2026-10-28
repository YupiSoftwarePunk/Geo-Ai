using System.ComponentModel.DataAnnotations;

namespace doc_reader.Application.DTO.Administration;

// Null means that a limit has not been agreed/configured; fixtures do not set production defaults.
public sealed record SystemSettingsResponse(long? MaxFileSizeBytes, int? ModelTimeoutSeconds, int? MaxConcurrentJobs);
public sealed record SaveSystemSettingsRequest(
    [Range(1, long.MaxValue)] long? MaxFileSizeBytes,
    [Range(1, int.MaxValue)] int? ModelTimeoutSeconds,
    [Range(1, int.MaxValue)] int? MaxConcurrentJobs);
public sealed record SystemStatusResponse(string Backend, string Model, string Postgres, string Qdrant, int? QueuedJobs, int? ProcessingJobs);
