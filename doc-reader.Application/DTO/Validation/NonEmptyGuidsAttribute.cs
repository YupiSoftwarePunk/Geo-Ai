using System.ComponentModel.DataAnnotations;

namespace doc_reader.Application.DTO.Validation;

[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property)]
public sealed class NonEmptyGuidsAttribute() : ValidationAttribute("Список должен содержать только непустые UUID.")
{
    public override bool IsValid(object? value) => value is null || value is IEnumerable<Guid> ids && ids.All(id => id != Guid.Empty);
}
