using doc_reader.Application.Models;

namespace doc_reader.Application.Contracts;

public interface IGeologicalDraftInspector
{
    string? Check(string question, IReadOnlyList<GeologicalDraftEvidence> evidence);
}
