using System.Text;
using doc_reader.Application.Exceptions;

namespace doc_reader.Application.Options;

// A conservative preflight bound. The later context builder accounts for
// system text, history and JSON escaping; bytes are not claimed to be tokens.
public sealed record PromptInputLimits(int ContextWindow, int OutputTokens, int OverheadTokens)
{
    public void Validate(string prompt, int? requestedContext = null, int? requestedOutput = null)
    {
        var window = requestedContext ?? ContextWindow;
        var output = requestedOutput ?? OutputTokens;
        if (window <= 0 || window > ContextWindow || output <= 0 || output > OutputTokens || OverheadTokens < 0 ||
            (long)window - output - OverheadTokens <= 0 ||
            Encoding.UTF8.GetByteCount(prompt) > (long)window - output - OverheadTokens)
            throw new ContextLimitExceededException();
    }
}
