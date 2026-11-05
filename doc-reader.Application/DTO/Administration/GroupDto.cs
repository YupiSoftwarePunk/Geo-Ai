using System.ComponentModel.DataAnnotations;
using doc_reader.Application.DTO.Validation;

namespace doc_reader.Application.DTO.Administration;

public sealed record GroupResponse(Guid Id, string Name, IReadOnlyList<Guid> UserIds);
public sealed record SaveGroupRequest([Required] string Name);
public sealed record SetGroupMembersRequest([Required, NonEmptyGuids] IReadOnlyList<Guid> UserIds)
{
    [NonEmptyGuids]
    public IReadOnlyList<Guid>? ExpectedUserIds { get; init; }
}
