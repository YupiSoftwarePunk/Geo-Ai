using System.Text.RegularExpressions;
using doc_reader.Domain.Entities;

namespace doc_reader.Infrastructure.AI;

// A conservative rejection filter, not a geological parser or proof of relevance.
// It may decline valid evidence and must never be used to certify a factual answer.
internal static class GeologicalEvidenceGuard
{
    internal const string Insufficient = "Недостаточно подтверждённых данных в доступных источниках. Уточните объект, период и необходимые сведения.";
    internal const string Ambiguous = "Возможны противоречия или неоднозначные единицы в источниках. Уточните объект, период и единицы измерения; необходима проверка специалистом.";
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex Number = new(@"[-+]?\d+(?:[.,]\d+)?", Options);
    private static readonly Regex Reserves = new(@"запас\p{L}*|ресурс\p{L}*|reserves?", Options);
    private static readonly Regex Grade = new(@"содержани\p{L}*|концентрац\p{L}*|\bgrade\b", Options);
    private static readonly Regex Coordinates = new(@"координат\p{L}*|широт\p{L}*|долгот\p{L}*|coordinates?", Options);
    private static readonly Regex Intervals = new(@"интервал\p{L}*|глубин\p{L}*|керн\p{L}*|depth", Options);
    private static readonly Regex Pages = new(@"страниц\p{L}*|странице|\bстр\.?\b|\bpages?\b", Options);
    private static readonly Regex Units = new(@"\b(г/т|g/t|кг|kg|тонн\p{L}*|т|метр\p{L}*|м|ft|feet|lbs?|pounds?|m3|м3)\b|%", Options);

    internal static string? Check(string question, IReadOnlyList<(Guid ChunkId, string Text)> evidence,
        IReadOnlyList<DocumentFragmentReference> fragments)
    {
        var categories = new[] { Reserves, Grade, Coordinates, Intervals }.Where(pattern => pattern.IsMatch(question)).ToArray();
        var pageRequested = Pages.IsMatch(question);
        if (categories.Length == 0 && !pageRequested) return null;
        var references = fragments.Where(reference => reference.DocumentId != Guid.Empty && reference.ChunkId != Guid.Empty)
            .GroupBy(reference => reference.ChunkId).ToDictionary(group => group.Key, group => group.First());
        var valid = evidence.Where(item => references.ContainsKey(item.ChunkId)).ToArray();
        if (valid.Length == 0 || pageRequested && !valid.Any(item => references[item.ChunkId].Page is > 0)) return Insufficient;
        foreach (var category in categories)
        {
            var lines = valid.SelectMany(item => item.Text.Split('\n')).Where(line => category.IsMatch(line) && Number.IsMatch(line)).ToArray();
            if (lines.Length == 0) return Insufficient;
            // Differing explicit values/units cannot be assumed to refer to the same
            // entity and time; require clarification instead of inventing a resolution.
            var units = lines.SelectMany(line => Units.Matches(line).Select(match => match.Value.ToLowerInvariant())).Distinct(StringComparer.Ordinal).Take(2).ToArray();
            var values = lines.SelectMany(line => Number.Matches(line).Select(match => match.Value.Replace(',', '.'))).Distinct(StringComparer.Ordinal).Take(2).ToArray();
            if ((ReferenceEquals(category, Coordinates) || ReferenceEquals(category, Intervals)) && values.Length < 2) return Insufficient;
            if ((ReferenceEquals(category, Reserves) || ReferenceEquals(category, Grade)) && values.Length > 1) return Ambiguous;
            if (units.Length > 1 || lines.Length > 1 && values.Length > 1) return Ambiguous;
            if ((ReferenceEquals(category, Reserves) || ReferenceEquals(category, Grade)) && units.Length == 0) return Ambiguous;
        }
        return null;
    }
}
