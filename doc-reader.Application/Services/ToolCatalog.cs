using System.Collections.Frozen;
using System.Text.Json;

namespace doc_reader.Application.Services;

// Registration is a server-side code decision, never controlled by agent data,
// request parameters or model output. Adding a handler requires security review.
public sealed class ToolCatalog
{
    private readonly FrozenDictionary<string, IToolHandler> handlers;

    public ToolCatalog() : this([new CalculatorToolHandler()]) { }

    internal ToolCatalog(IEnumerable<IToolHandler> approvedHandlers)
    {
        var entries = approvedHandlers.ToArray();
        if (entries.Any(handler => string.IsNullOrWhiteSpace(handler.Name) || Forbidden.Contains(handler.Name)))
            throw new ArgumentException("Invalid tool registration.", nameof(approvedHandlers));
        handlers = entries.ToFrozenDictionary(handler => handler.Name, StringComparer.Ordinal);
    }

    internal bool TryGet(string name, out IToolHandler handler) => handlers.TryGetValue(name, out handler!);

    private static readonly FrozenSet<string> Forbidden = new[]
    {
        "execute_command", "make_payment", "change_plc", "change_journal_entries", "send_document"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
}

internal interface IToolHandler
{
    string Name { get; }
    JsonElement Execute(JsonElement arguments);
}

internal sealed class CalculatorToolHandler : IToolHandler
{
    public string Name => "calculator";
    public JsonElement Execute(JsonElement arguments) => JsonSerializer.SerializeToElement(CalculatorTool.Calculate(arguments));
}
