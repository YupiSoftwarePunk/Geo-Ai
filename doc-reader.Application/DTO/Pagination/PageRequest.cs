using System.ComponentModel.DataAnnotations;
using System.Globalization;

namespace doc_reader.Application.DTO.Pagination;

public abstract class PageRequest
{
    [Range(1, int.MaxValue)]
    public int? Limit { get; init; }
}

public sealed class ListPageRequest : PageRequest
{
    [Range(0, int.MaxValue)]
    public int Offset { get; init; }
}

public sealed class MessagePageRequest : PageRequest, IValidatableObject
{
    public string? BeforeMessageId { get; init; }

    public long? GetBeforeId() => BeforeMessageId is null ? null : long.Parse(BeforeMessageId, NumberStyles.None, CultureInfo.InvariantCulture);

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (BeforeMessageId is not null &&
            (BeforeMessageId.Length == 0 || BeforeMessageId[0] == '0' || BeforeMessageId.Any(character => !char.IsAsciiDigit(character)) ||
             !long.TryParse(BeforeMessageId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0))
            yield return new ValidationResult("Укажите положительный десятичный ID сообщения.", [nameof(BeforeMessageId)]);
    }
}
