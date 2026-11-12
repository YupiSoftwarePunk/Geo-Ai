using System.Collections.Frozen;
using System.Text.Json;
using doc_reader.Application.Contracts;

namespace doc_reader.Application.Services;

// Registration is a server-side code decision, never controlled by agent data,
// request parameters or model output. Adding a handler requires security review.
public sealed class ToolCatalog
{
    private readonly FrozenDictionary<string, IToolHandler> handlers;

    public ToolCatalog() : this([new CalculatorToolHandler()]) { }
    public ToolCatalog(SamplingAnalysisService sampling, IAgentMessageStore agents, IAgentDocumentStore documents)
        : this([new CalculatorToolHandler(), new SamplingAnalysisToolHandler(sampling, agents, documents)]) { }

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
    Task<JsonElement> ExecuteAsync(JsonElement arguments, ToolExecutionContext context, CancellationToken token);
}

internal sealed record ToolExecutionContext(Guid UserId, Guid ChatId);

internal sealed class CalculatorToolHandler : IToolHandler
{
    public string Name => "calculator";
    public Task<JsonElement> ExecuteAsync(JsonElement arguments, ToolExecutionContext context, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(JsonSerializer.SerializeToElement(CalculatorTool.Calculate(arguments)));
    }
}
