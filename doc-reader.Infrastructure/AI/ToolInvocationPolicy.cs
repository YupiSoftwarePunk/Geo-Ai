namespace doc_reader.Infrastructure.AI;

// MVP has no approved executable tools. Agent AllowedTools is configuration metadata,
// not an execution grant. Never use model-supplied names or arguments as authority.
internal static class ToolInvocationPolicy
{
    internal static void RejectIfRequested(bool requested)
    {
        if (requested) throw new InvalidOperationException("External tools are unavailable.");
    }
}
