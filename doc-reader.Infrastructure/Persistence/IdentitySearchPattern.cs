namespace doc_reader.Infrastructure.Persistence;

internal static class IdentitySearchPattern
{
    // User input is a literal substring, not a SQL LIKE pattern.
    internal static string? Create(string? search) => string.IsNullOrWhiteSpace(search) ? null :
        "%" + search.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
}
