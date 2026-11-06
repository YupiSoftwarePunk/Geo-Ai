using doc_reader.Application.Models;

namespace doc_reader.Infrastructure.Documents;

// Root-level ATX/Setext headings only. Inline markup, lists, HTML and code remain source text.
internal static class MarkdownTextSegments
{
    public static IReadOnlyList<ExtractionSegment> Extract(string text, CancellationToken token)
    {
        var segments = new List<ExtractionSegment>();
        var sections = new List<(int Level, string Title)>();
        var body = new List<string>();
        int? paragraphStart = null;
        char fence = '\0';
        var fenceLength = 0;
        var htmlBlock = false;

        void FlushBody()
        {
            var value = string.Join('\n', body);
            if (!string.IsNullOrWhiteSpace(value))
                segments.Add(new(segments.Count, value, sectionPath: sections.Select(s => s.Title)));
            body.Clear();
            paragraphStart = null;
        }

        void Heading(string title, int level)
        {
            FlushBody();
            sections.RemoveAll(s => s.Level >= level);
            sections.Add((level, title));
            segments.Add(new(segments.Count, title, ExtractionSegmentKind.Heading,
                sectionPath: sections.Select(s => s.Title), headingLevel: level));
        }

        foreach (var line in text.Split('\n'))
        {
            token.ThrowIfCancellationRequested();
            var trimmed = line.TrimStart(' ');
            var root = line.Length - trimmed.Length <= 3 && !trimmed.StartsWith('\t');
            if (fence != '\0')
            {
                body.Add(line);
                if (root && trimmed.TakeWhile(c => c == fence).Count() >= fenceLength &&
                    trimmed.Trim(fence, ' ', '\t').Length == 0) fence = '\0';
                paragraphStart = null;
                continue;
            }
            // Conservatively keep an HTML-looking block opaque until a blank line.
            if (htmlBlock || root && trimmed.StartsWith('<'))
            {
                body.Add(line);
                htmlBlock = !string.IsNullOrWhiteSpace(line);
                paragraphStart = null;
                continue;
            }
            if (root && TryOpenFence(trimmed, out var marker, out var length))
            {
                fence = marker; fenceLength = length;
                body.Add(line); paragraphStart = null;
                continue;
            }
            if (root && TryAtx(trimmed, out var title, out var level))
            {
                Heading(title, level);
                continue;
            }
            if (root && paragraphStart.HasValue && TrySetext(trimmed, out level))
            {
                var start = paragraphStart.Value;
                title = string.Join('\n', body.Skip(start).Select(s => s.Trim()));
                body.RemoveRange(start, body.Count - start);
                Heading(title, level);
                continue;
            }
            if (!root || string.IsNullOrWhiteSpace(line) || IsBlockStart(trimmed)) paragraphStart = null;
            else paragraphStart ??= body.Count;
            body.Add(line);
        }
        FlushBody();
        return segments;
    }

    private static bool TryOpenFence(string line, out char marker, out int length)
    {
        marker = line.Length == 0 ? '\0' : line[0];
        var character = marker;
        length = marker is '`' or '~' ? line.TakeWhile(c => c == character).Count() : 0;
        return length >= 3 && (marker != '`' || !line[length..].Contains('`'));
    }

    private static bool TryAtx(string line, out string title, out int level)
    {
        level = line.TakeWhile(c => c == '#').Count();
        title = "";
        if (level is < 1 or > 6 || line.Length > level && line[level] is not (' ' or '\t')) return false;
        title = line[level..].Trim(' ', '\t');
        var end = title.Length;
        while (end > 0 && title[end - 1] == '#') end--;
        if (end < title.Length && (end == 0 || title[end - 1] is ' ' or '\t')) title = title[..end].TrimEnd(' ', '\t');
        // Empty headings have no section title in this extraction contract; retain their source as text.
        return title.Length > 0;
    }

    private static bool TrySetext(string line, out int level)
    {
        var value = line.TrimEnd(' ', '\t');
        level = value.StartsWith('=') ? 1 : 2;
        return value.Length > 0 && value[0] is '=' or '-' && value.All(c => c == value[0]);
    }

    private static bool IsBlockStart(string line)
    {
        if (line.StartsWith('>') || line.StartsWith('#') || line.StartsWith("- ", StringComparison.Ordinal) ||
            line.StartsWith("+ ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal) ||
            TrySetext(line, out _)) return true;
        var digits = line.TakeWhile(char.IsAsciiDigit).Count();
        return digits > 0 && digits + 1 < line.Length && line[digits] is '.' or ')' && line[digits + 1] is ' ' or '\t';
    }
}
