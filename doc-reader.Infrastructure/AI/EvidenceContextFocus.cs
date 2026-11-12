using System.Text.RegularExpressions;

namespace doc_reader.Infrastructure.AI;

// Keep original contiguous text around explicit identifiers; never synthesize evidence.
internal static class EvidenceContextFocus
{
    private static readonly Regex Identifiers = new(@"[\p{L}\p{N}]+(?:[-_/][\p{L}\p{N}]+)+", RegexOptions.CultureInvariant);

    internal static (ConversationContextBuilder.Passage Passage, bool Matched) Focus(ConversationContextBuilder.Passage passage, string question)
    {
        var identifiers = Identifiers.Matches(question).Select(match => match.Value)
            .Where(value => value.Any(char.IsDigit)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var positions = identifiers.Select(id => passage.Text.IndexOf(id, StringComparison.OrdinalIgnoreCase))
            .Where(position => position >= 0).ToArray();
        if (positions.Length == 0) return (passage, false);
        var start = positions.Min();
        var end = positions.Max() + identifiers.Where(id => passage.Text.IndexOf(id, StringComparison.OrdinalIgnoreCase) == positions.Max())
            .Select(id => id.Length).DefaultIfEmpty(0).Max();
        var previousLine = start == 0 ? -1 : passage.Text.LastIndexOf('\n', start - 1);
        start = previousLine + 1;
        if (start > 0) { var prior = passage.Text.LastIndexOf('\n', Math.Max(0, start - 2)); start = prior + 1; }
        var nextLine = passage.Text.IndexOf('\n', end);
        end = nextLine < 0 ? passage.Text.Length : nextLine;
        if (end < passage.Text.Length) { var after = passage.Text.IndexOf('\n', end + 1); end = after < 0 ? passage.Text.Length : after; }
        var focused = passage.Text[start..end];
        var reference = passage.Reference is { } value && (start != 0 || end != passage.Text.Length)
            ? value with { IsTruncated = true } : passage.Reference;
        return (passage with { Text = focused, Reference = reference }, true);
    }
}
