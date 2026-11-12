using doc_reader.Domain.Entities;

namespace doc_reader.Application.Models;

public sealed record GeologicalDraftRequest(string Goal, IReadOnlyList<Guid> DocumentIds, bool IncludeSamplingAnalysis = false);
public sealed record GeologicalDraftLimits(int? MaxDocuments, int? MaxFragments, int? MaxCharacters);
public sealed record GeologicalDraftCitation(Guid DocumentId, Guid FragmentId, string ContentHash, string FragmentHash,
    int Ordinal, int? Page, string? Section, string? ExtractionKey);
public sealed record GeologicalDraftStatement(string Text, GeologicalDraftCitation Citation)
{
    public IReadOnlyList<GeologicalDraftCitation> Citations { get; init; } = [Citation];
}
public sealed record GeologicalDraftSynthesis(string Text, IReadOnlyList<(Guid FragmentId, string Quote)> Evidence);
public sealed record GeologicalDraftSection(string Title, IReadOnlyList<GeologicalDraftStatement> Statements,
    string? Placeholder, IReadOnlyList<string> Warnings);
public sealed record GeologicalDraft(string Goal, IReadOnlyList<GeologicalDraftSection> Sections,
    SamplingAnalysisResult? SamplingAnalysis, IReadOnlyList<string> Assumptions, bool RequiresSpecialistReview);
public sealed record GeologicalDraftEvidence(string Text, GeologicalDraftCitation Citation);
