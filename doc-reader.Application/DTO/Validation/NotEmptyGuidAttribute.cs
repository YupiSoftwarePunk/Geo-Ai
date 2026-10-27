using System.ComponentModel.DataAnnotations;

namespace doc_reader.Application.DTO.Validation;

[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property)]
public sealed class NotEmptyGuidAttribute() : ValidationAttribute("Укажите непустой UUID.")
{
    public override bool IsValid(object? value) => value is Guid id && id != Guid.Empty;
}
