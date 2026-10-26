namespace doc_reader.Application.Options;

public sealed record PaginationOptions(int DefaultPageSize, int MaxPageSize)
{
    public static PaginationOptions Default { get; } = new(50, 100);

    public int GetLimit(int? requested)
    {
        var limit = requested ?? DefaultPageSize;
        if (limit < 1 || limit > MaxPageSize) throw new ArgumentOutOfRangeException(nameof(requested));
        return limit;
    }
}
