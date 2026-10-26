using doc_reader.Application.DTO.Serialization;
using System.Text.Json.Serialization;

namespace doc_reader.Application.DTO.Processing;

[JsonConverter(typeof(StringEnumConverter<ProcessingStatus>))]
public enum ProcessingStatus
{
    [JsonStringEnumMemberName("queued")] Queued,
    [JsonStringEnumMemberName("processing")] Processing,
    [JsonStringEnumMemberName("succeeded")] Succeeded,
    [JsonStringEnumMemberName("succeeded_with_warnings")] SucceededWithWarnings,
    [JsonStringEnumMemberName("failed")] Failed
}

// A background processing result; HTTP failures use DTO/Errors/ApiErrorResponse.
public sealed record ProcessingIssue(string Code, string Message);

