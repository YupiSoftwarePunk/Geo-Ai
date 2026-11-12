using doc_reader.Application.Contracts;
using doc_reader.Application.Models;
using doc_reader.Domain.Entities;

namespace doc_reader.Infrastructure.AI;

public sealed class GeologicalDraftInspector : IGeologicalDraftInspector
{
    public string? Check(string question, IReadOnlyList<GeologicalDraftEvidence> evidence) =>
        GeologicalEvidenceGuard.Check(question, evidence.Select(item => (item.Citation.FragmentId, item.Text)).ToArray(),
            evidence.Select(item => new DocumentFragmentReference(item.Citation.DocumentId, item.Citation.FragmentId,
                item.Citation.FragmentId, item.Citation.Ordinal, item.Citation.Page, item.Citation.Section,
                item.Citation.ContentHash, item.Citation.ExtractionKey, null)).ToArray());
}
