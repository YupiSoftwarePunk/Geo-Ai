namespace doc_reader.Infrastructure.Documents;

internal static class DocumentTextSplitter
{
    public static List<string> Split(string text, int size, int overlap, CancellationToken token = default, bool preserveEdgeTabs = false) =>
        Enumerate(text, size, overlap, token, preserveEdgeTabs).ToList();

    internal static IEnumerable<string> Enumerate(string text, int size, int overlap, CancellationToken token, bool preserveEdgeTabs)
    {
        if (size <= 0 || overlap < 0 || overlap >= size) throw new ArgumentException("Invalid fragmentation settings.");
        if (string.IsNullOrWhiteSpace(text)) yield break;
        var start = 0;
        while (start < text.Length)
        {
            token.ThrowIfCancellationRequested();
            var end = (int)Math.Min((long)start + size, text.Length);
            // Keep a supplementary Unicode character intact even with a one-code-unit chunk size.
            if (end < text.Length && char.IsHighSurrogate(text[end - 1]) && char.IsLowSurrogate(text[end])) end++;
            if (end < text.Length)
            {
                var whitespace = end - 1;
                while (whitespace > start && !char.IsWhiteSpace(text[whitespace])) whitespace--;
                if (whitespace > start) end = whitespace;
            }
            var fragment = preserveEdgeTabs ? text[start..end].Trim(' ', '\r', '\n') : text[start..end].Trim();
            if (!string.IsNullOrWhiteSpace(fragment)) yield return fragment;
            if (end == text.Length) break;
            var next = Math.Max(start + 1, end - overlap);
            if (next < text.Length && char.IsLowSurrogate(text[next]) && char.IsHighSurrogate(text[next - 1]))
                next = next - 1 > start ? next - 1 : next + 1;
            start = next;
        }
    }
}
