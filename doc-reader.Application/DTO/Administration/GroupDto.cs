using System.ComponentModel.DataAnnotations;

namespace doc_reader.Application.DTO.Administration;

public sealed record GroupResponse(Guid Id, string Name, IReadOnlyList<Guid> UserIds);
public sealed record SaveGroupRequest([Required] string Name);
public sealed record SetGroupMembersRequest([Required] IReadOnlyList<Guid> UserIds);
