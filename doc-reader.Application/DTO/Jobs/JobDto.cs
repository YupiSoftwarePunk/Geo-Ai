using doc_reader.Application.DTO.Validation;
using doc_reader.Application.DTO.Serialization;
using doc_reader.Application.DTO.Processing;
using System.Text.Json.Serialization;
using System.ComponentModel.DataAnnotations;

namespace doc_reader.Application.DTO.Jobs;

[JsonConverter(typeof(StringEnumConverter<JobKind>))]
public enum JobKind
{
    [JsonStringEnumMemberName("document_indexing")] DocumentIndexing
}

public sealed record ProcessingJobResponse(
    Guid Id,
    JobKind Kind,
    Guid DocumentId,
    ProcessingStatus Status,
    int Attempt,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? StartedAtUtc,
    DateTimeOffset? FinishedAtUtc,
    IReadOnlyList<ProcessingIssue> Warnings,
    ProcessingIssue? Failure);

public sealed record RetryProcessingJobRequest([NotEmptyGuid] Guid JobId);
public sealed record CreateProcessingJobRequest([NotEmptyGuid] Guid DocumentId, Guid? KnowledgeSourceId = null) : IValidatableObject
{
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (KnowledgeSourceId == Guid.Empty) yield return new("Укажите непустой UUID источника.", [nameof(KnowledgeSourceId)]);
    }
}
