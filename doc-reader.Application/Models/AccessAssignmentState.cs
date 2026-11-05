namespace doc_reader.Application.Models;

public sealed record AccessAssignmentState(IReadOnlyList<Guid> UserIds, IReadOnlyList<Guid> GroupIds)
{
    public void Validate()
    {
        if (UserIds is null || GroupIds is null || UserIds.Concat(GroupIds).Any(id => id == Guid.Empty))
            throw new ArgumentException("Invalid expected access state.");
    }

    public bool Matches(IEnumerable<Guid> users, IEnumerable<Guid> groups) =>
        UserIds.ToHashSet().SetEquals(users) && GroupIds.ToHashSet().SetEquals(groups);
}
