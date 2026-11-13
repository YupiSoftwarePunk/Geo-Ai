using System.Text;

namespace doc_reader.Infrastructure.Logging;

// Handles managed Console writers only. Native handles and replaced writers are outside this boundary.
public sealed class RedactingConsoleWriter(TextWriter destination) : TextWriter
{
    public override Encoding Encoding => destination.Encoding;
    public override void Write(char value) { }
    public override void Write(string? value) { if (value is not null) Emit(value.AsSpan()); }
    public override void Write(char[]? buffer, int index, int count)
    {
        if (buffer is not null) Emit(buffer.AsSpan(index, count));
    }
    public override void WriteLine(string? value) => Emit(value.AsSpan());
    public override void WriteLine() => Emit(ReadOnlySpan<char>.Empty);
    public override void Flush() => destination.Flush();
    private void Emit(ReadOnlySpan<char> value)
    {
        // Only emit fixed phrases, never a substring or representation of the input.
        var message = value.Contains("Audit fallback unavailable; an event was not retained.".AsSpan(), StringComparison.Ordinal)
            ? "[audit fallback unavailable: event not retained]"
            : value.Contains("Audit fallback events remain in memory at shutdown.".AsSpan(), StringComparison.Ordinal)
                ? "[audit fallback pending at shutdown]"
                : "[backend output redacted]";
        destination.WriteLine(message);
    }
}
