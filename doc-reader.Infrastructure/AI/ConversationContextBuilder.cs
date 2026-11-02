using System.Text;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;

namespace doc_reader.Infrastructure.AI;

// A conservative UTF-8 byte estimate, not a tokenizer for arbitrary model families.
// Reserve model/template-specific overhead separately; never let runtime silently trim the question/instructions.
internal static class ConversationContextBuilder
{
    private const string DocumentHeading = "\n\nRetrieved document context:\n";
    internal sealed record Passage(string Source, string Text);
    internal sealed record Context(IReadOnlyList<ConversationTurn> Messages, IReadOnlyList<string> Sources);

    internal static Context Build(string instructions, string question, IReadOnlyList<ConversationTurn> history,
        IReadOnlyList<Passage> passages, int window, int outputTokens, int overheadTokens)
    {
        if (window <= 0 || outputTokens <= 0 || overheadTokens < 0) throw new ContextLimitExceededException();
        var available = (long)window - outputTokens - overheadTokens;
        var system = instructions;
        var fixedCost = Cost(new("system", system)) + Cost(new("user", question));
        if (fixedCost > available) throw new ContextLimitExceededException();
        var remaining = available - fixedCost;
        var pairs = new List<(ConversationTurn User, ConversationTurn Assistant)>();
        ConversationTurn? user = null;
        foreach (var turn in history)
        {
            if (turn.Role == "user") user = string.IsNullOrWhiteSpace(turn.Content) ? null : turn;
            else
            {
                if (turn.Role == "assistant" && user is not null && !string.IsNullOrWhiteSpace(turn.Content)) pairs.Add((user, turn));
                user = null;
            }
        }
        var selected = new List<(ConversationTurn User, ConversationTurn Assistant)>();
        // Keep the most recent exchange available to interpret follow-up RAG questions.
        // If this leaves no room for any passage, retry with documents and no history.
        if (passages.Count > 0 && pairs.Count > 0)
        {
            var latest = pairs[^1];
            var cost = Cost(latest.User) + Cost(latest.Assistant);
            if (cost < remaining) { selected.Add(latest); remaining -= cost; }
        }
        var sources = new List<string>();
        var context = new StringBuilder();
        foreach (var passage in passages)
        {
            if (string.IsNullOrWhiteSpace(passage.Text)) continue;
            var prefix = (context.Length == 0 ? DocumentHeading : "\n\n") +
                "Source: " + doc_reader.Application.Services.DocumentLinks.DisplayName(passage.Source) + "\n";
            var textBudget = remaining - Encoding.UTF8.GetByteCount(prefix);
            if (textBudget <= 0) continue;
            var text = Prefix(passage.Text, textBudget);
            if (string.IsNullOrWhiteSpace(text)) continue;
            context.Append(prefix).Append(text);
            remaining -= Encoding.UTF8.GetByteCount(prefix) + Encoding.UTF8.GetByteCount(text);
            sources.Add(passage.Source);
        }
        if (passages.Count > 0 && sources.Count == 0)
        {
            if (selected.Count > 0) return Build(instructions, question, [], passages, window, outputTokens, overheadTokens);
            throw new ContextLimitExceededException();
        }
        system += context;

        // Retain a contiguous suffix of complete exchanges; never send an orphan assistant turn.
        foreach (var pair in pairs.Take(pairs.Count - selected.Count).Reverse())
        {
            var cost = Cost(pair.User) + Cost(pair.Assistant);
            if (cost > remaining) break;
            remaining -= cost;
            selected.Add(pair);
        }
        selected.Reverse();
        var messages = new List<ConversationTurn> { new("system", system) };
        foreach (var pair in selected) { messages.Add(pair.User); messages.Add(pair.Assistant); }
        messages.Add(new("user", question));
        return new(messages, sources.Distinct(StringComparer.Ordinal).ToArray());
    }

    internal static long Estimate(IReadOnlyList<ConversationTurn> messages) => messages.Sum(Cost);
    private static long Cost(ConversationTurn turn) => (long)Encoding.UTF8.GetByteCount(turn.Role) + Encoding.UTF8.GetByteCount(turn.Content);

    private static string Prefix(string text, long budget)
    {
        var length = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Utf8SequenceLength > budget) break;
            length += rune.Utf16SequenceLength;
            budget -= rune.Utf8SequenceLength;
        }
        return text[..length];
    }
}
