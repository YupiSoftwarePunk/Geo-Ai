using System.ComponentModel.DataAnnotations;
using doc_reader.Application.DTO.Validation;

namespace doc_reader.Application.DTO.Administration;

public sealed record DepartmentResponse(Guid Id, string Name);
public sealed record CreateDepartmentRequest([Required] string Name);
public sealed record SetUserDepartmentsRequest([Required, NonEmptyGuids] IReadOnlyList<Guid> DepartmentIds);
public sealed record UserDepartmentsResponse(Guid UserId, IReadOnlyList<Guid> DepartmentIds);
public sealed record SetDepartmentScopeRequest(bool IsSharedAcrossDepartments, [Required, NonEmptyGuids] IReadOnlyList<Guid> DepartmentIds) : IValidatableObject
{
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (IsSharedAcrossDepartments && DepartmentIds is { Count: > 0 })
            yield return new ValidationResult("Общий ресурс не должен содержать список подразделений.", [nameof(DepartmentIds)]);
    }
}
public sealed record DepartmentScopeResponse(bool IsSharedAcrossDepartments, IReadOnlyList<Guid> DepartmentIds);
