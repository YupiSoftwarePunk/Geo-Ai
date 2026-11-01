namespace doc_reader.Infrastructure.Documents;

internal static class DocumentTextSplitter
{
    public static List<string> Split(string text, int size, int overlap)
    {
        if (size <= 0 || overlap < 0 || overlap >= size) throw new ArgumentException("Invalid fragmentation settings.");
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return result;
        var start = 0;
        while (start < text.Length)
        {
            var end = (int)Math.Min((long)start + size, text.Length);
            if (end < text.Length)
            {
                var whitespace = end - 1;
                while (whitespace > start && !char.IsWhiteSpace(text[whitespace])) whitespace--;
                if (whitespace > start) end = whitespace;
            }
            var fragment = text[start..end].Trim();
            if (fragment.Length > 0) result.Add(fragment);
            if (end == text.Length) break;
            start = Math.Max(start + 1, end - overlap);
        }
        return result;
    }
}
