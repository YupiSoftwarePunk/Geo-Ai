using doc_reader.Application.Models;

namespace doc_reader.Application.Contracts;

// Null means the model did not produce a safely verifiable selection.
public interface IGeologicalDraftSummarizer
{
    Task<GeologicalDraftSynthesis?> SynthesizeAsync(AgentGenerationSettings settings, string question,
        IReadOnlyList<GeologicalDraftEvidence> candidates, IReadOnlyList<SourceDocument> documents,
        Func<CancellationToken, Task> validateAccess, CancellationToken token) => Task.FromResult<GeologicalDraftSynthesis?>(null);
    Task<IReadOnlyList<(Guid FragmentId, string Quote)>?> SelectAsync(AgentGenerationSettings settings, string question,
        IReadOnlyList<GeologicalDraftEvidence> candidates, IReadOnlyList<SourceDocument> documents,
        Func<CancellationToken, Task> validateAccess, CancellationToken token);
}
