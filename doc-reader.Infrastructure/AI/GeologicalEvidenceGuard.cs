using System.Globalization;
using System.Text.RegularExpressions;
using doc_reader.Domain.Entities;

namespace doc_reader.Infrastructure.AI;

// Conservative, lexical preflight only: it cannot establish geological truth or semantic entailment.
internal static class GeologicalEvidenceGuard
{
    internal const string Insufficient = "Недостаточно подтверждённых данных в доступных источниках. Уточните объект, период и необходимые сведения.";
    internal const string Ambiguous = "Возможны противоречия или неоднозначные единицы в источниках. Уточните объект, период и единицы измерения; необходима проверка специалистом.";
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex Number = new(@"[-+]?\d+(?:[.,]\d+)?", Options);
    private static readonly Regex Reserves = new(@"запас\p{L}*|ресурс\p{L}*|reserves?|resources?", Options);
    private static readonly Regex Grade = new(@"содержани\p{L}*|концентрац\p{L}*|\bgrade\b", Options);
    private static readonly Regex Coordinates = new(@"координат\p{L}*|широт\p{L}*|долгот\p{L}*|coordinates?", Options);
    private static readonly Regex Intervals = new(@"интервал\p{L}*|глубин\p{L}*|керн\p{L}*|depth", Options);
    private static readonly Regex Pages = new(@"страниц\p{L}*|\bстр\.?|\bpages?\b", Options);
    private const string UnitPattern = @"(?:г\s*/\s*т|g\s*/\s*t|g\s*/\s*tonne|кг|kg|килограмм\p{L}*|тонн\p{L}*|tonnes?|tons?|ppm|ppb|т|млн\.?\s*т|млн\.?\s*тонн\p{L}*|mt|метр\p{L}*|м|meters?|metres?|m|ft|feet|foot|фут\p{L}*|lbs?|pounds?|м³|м3|m³|m3|куб\.?\s*м|cubic\s+met(?:er|re)s?|%)";
    private static readonly Regex Measurement = new($@"(?<value>[-+]?\d+(?:[.,]\d+)?)\s*(?<unit>{UnitPattern})(?:\b|$|\s|[.,;:])", Options);
    private static readonly Regex Percent = new(@"(?<value>[-+]?\d+(?:[.,]\d+)?)\s*(?<unit>%)", Options);
    private static readonly Regex Entity = new(@"(?:месторождени\p{L}*|участк\p{L}*|скважин\p{L}*|рудник\p{L}*|deposit|field|borehole)\s+(?:имени\s+|name\s+)?[«""]?(?<name>[\p{L}\p{N}][\p{L}\p{N}_-]*)", Options);
    private static readonly Regex EntityIntroducer = new(@"месторождени\p{L}*|участк\p{L}*|скважин\p{L}*|рудник\p{L}*|\bdeposit\b|\bborehole\b", Options);
    private static readonly Regex Year = new(@"\b(?:19|20)\d{2}\b", Options);
    private static readonly Regex Stage = new(@"(?:этап\p{L}*|стади\p{L}*|stage|phase)\s*(?<stage>\d+|[ivx]+|[\p{L}][\p{L}-]*)", Options);
    private static readonly Regex Range = new(@"(?<from>[-+]?\d+(?:[.,]\d+)?)\s*(?:–|—|-|\.\.|до|to)\s*(?<to>[-+]?\d+(?:[.,]\d+)?)\s*(?<unit>км|km|метр\p{L}*|м|m|ft|feet|фут\p{L}*)\b", Options);

    private static readonly Regex RelativePeriod = new(@"прошл\p{L}*\s+(?:год\p{L}*|месяц\p{L}*|квартал\p{L}*)|текущ\p{L}*\s+(?:год\p{L}*|месяц\p{L}*|квартал\p{L}*)|last\s+year|this\s+year", Options);
    private static readonly Regex[] OreTypes = [new(@"золот\p{L}*|\bgold\b", Options), new(@"медь|медн\p{L}*|\bcopper\b", Options),
        new(@"желез\p{L}*|\biron\b", Options), new(@"серебр\p{L}*|\bsilver\b", Options)];
    private static readonly Regex CoordinatePair = new(@"(?:[-+]?\d+(?:[.,]\d+)?\s*[,;/]\s*[-+]?\d+(?:[.,]\d+)?|широт\p{L}*\s*[:=]?\s*[-+]?\d+(?:[.,]\d+)?\s*[,;]?\s*долгот\p{L}*\s*[:=]?\s*[-+]?\d+(?:[.,]\d+)?)", Options);

    internal static string? Check(string question, IReadOnlyList<(Guid ChunkId, string Text)> evidence,
        IReadOnlyList<DocumentFragmentReference> fragments)
    {
        var categories = new[] { Reserves, Grade, Coordinates, Intervals }.Where(pattern => pattern.IsMatch(question)).ToArray();
        var pageRequested = Pages.IsMatch(question);
        if (categories.Length == 0 && !pageRequested) return null;
        var references = fragments.Where(reference => reference.DocumentId != Guid.Empty && reference.ChunkId != Guid.Empty)
            .GroupBy(reference => reference.ChunkId).ToDictionary(group => group.Key, group => group.First());
        var valid = evidence.Where(item => references.ContainsKey(item.ChunkId)).ToArray();
        if (valid.Length == 0) return Insufficient;
        var entities = Entity.Matches(question).Select(match => match.Groups["name"].Value).ToArray();
        if (EntityIntroducer.IsMatch(question) && entities.Length == 0) return Insufficient;
        if (RelativePeriod.IsMatch(question)) return Insufficient;
        var ores = OreTypes.Where(pattern => pattern.IsMatch(question)).ToArray();
        var years = Year.Matches(question).Select(match => match.Value).Distinct().ToArray();
        var stages = Stage.Matches(question).Select(match => match.Groups["stage"].Value).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var ranges = Range.Matches(question).Select(NormalizeRange).ToArray();
        bool MatchesQualifiers(string text) => ores.All(pattern => pattern.IsMatch(text)) && entities.All(name => Entity.Matches(text).Any(m => string.Equals(m.Groups["name"].Value, name, StringComparison.OrdinalIgnoreCase))) &&
            years.All(year => Year.Matches(text).Any(m => m.Value == year)) &&
            stages.All(stage => Stage.Matches(text).Any(m => string.Equals(m.Groups["stage"].Value, stage, StringComparison.OrdinalIgnoreCase))) &&
            ranges.All(range => Range.Matches(text).Any(m => NormalizeRange(m) == range));
        if (Intervals.IsMatch(question) && Number.Matches(question).Count >= 2 && ranges.Length == 0) return Insufficient;
        // A qualifier in a different fragment/line does not establish that it applies to a value.
        var qualified = valid.SelectMany(item => item.Text.Split('\n').Select(line => (item.ChunkId, Line: line)))
            .Where(item => MatchesQualifiers(item.Line)).ToArray();
        if (qualified.Length == 0 || pageRequested && !qualified.Any(item => references[item.ChunkId].Page is > 0)) return Insufficient;
        foreach (var category in categories)
        {
            var lines = qualified.Select(item => item.Line).Where(line => category.IsMatch(line) && Number.IsMatch(line)).ToArray();
            if (lines.Length == 0) return Insufficient;
            var valueLines = lines.Select(line => Year.Replace(Stage.Replace(Range.Replace(line, " "), " "), " ")).ToArray();
            var measurements = valueLines.SelectMany(line => Measurement.Matches(line).Concat(Percent.Matches(line)))
                .Select(match => (Value: NormalizeNumber(match.Groups["value"].Value), Unit: NormalizeUnit(match.Groups["unit"].Value))).Distinct().ToArray();
            if (ReferenceEquals(category, Coordinates) || ReferenceEquals(category, Intervals))
            {
                if (ReferenceEquals(category, Coordinates) && lines.Any(line => !CoordinatePair.IsMatch(line))) return Insufficient;
                if (ReferenceEquals(category, Intervals) && lines.Any(line => !Range.IsMatch(line))) return Insufficient;
                if (lines.SelectMany(line => Range.Matches(line).Select(NormalizeRange)).Distinct().Skip(1).Any() && ranges.Length == 0) return Ambiguous;
            }
            else
            {
                if (measurements.Length == 0 || valueLines.Any(line => !Measurement.IsMatch(line) && !Percent.IsMatch(line))) return Ambiguous;
                if (measurements.Select(item => item.Unit).Distinct().Skip(1).Any() || measurements.Select(item => item.Value).Distinct().Skip(1).Any()) return Ambiguous;
            }
        }
        return null;
    }
    private static string NormalizeNumber(string value) => decimal.TryParse(value.Replace(',', '.'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
        CultureInfo.InvariantCulture, out var number) ? number.ToString(CultureInfo.InvariantCulture) : value;
    private static string NormalizeUnit(string unit)
    {
        var text = unit.ToLowerInvariant().Replace(" ", "").Replace(".", "");
        if (text is "т" or "тонна" or "тонны" or "тонн" or "tonne" or "tonnes") return "tonne";
        if (text is "кг" or "kg" or "килограмм" or "килограмма" or "килограммов") return "kg";
        if (text is "г/т" or "g/t" or "g/tonne") return "g/t";
        if (text is "м" or "m" or "метр" or "метра" or "метров" or "meter" or "meters" or "metre" or "metres") return "m";
        if (text is "ft" or "feet" or "foot" or "фут" or "фута" or "футов") return "ft";
        if (text is "м3" or "м³" or "m3" or "m³" or "кубм") return "m3";
        return text;
    }
    private static string NormalizeRange(Match match) => NormalizeNumber(match.Groups["from"].Value) + ":" +
        NormalizeNumber(match.Groups["to"].Value) + ":" + NormalizeUnit(match.Groups["unit"].Value);
}
