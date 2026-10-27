using System.Globalization;
using doc_reader.Domain.Entities;

namespace doc_reader.Application.Models;

public sealed record PageResult<T>(IReadOnlyList<T> Items, int Limit, bool HasMore, int? NextOffset = null, string? NextCursor = null);

public static class PageResult
{
    public static PageResult<T> FromOffset<T>(IReadOnlyList<T> rows, int limit, int offset)
    {
        var items = rows.Take(limit).ToArray();
        var more = rows.Count > limit;
        return new(items, limit, more, more ? checked(offset + items.Length) : null);
    }

    public static PageResult<T> FromMessages<T>(IReadOnlyList<ChatMessage> rows, int limit, Func<ChatMessage, T> map)
    {
        var items = rows.Skip(Math.Max(0, rows.Count - limit)).ToArray();
        var more = rows.Count > limit;
        return new(items.Select(map).ToArray(), limit, more,
            NextCursor: more ? items[0].Id.ToString(CultureInfo.InvariantCulture) : null);
    }
}
