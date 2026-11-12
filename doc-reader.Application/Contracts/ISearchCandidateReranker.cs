using doc_reader.Application.Models;

namespace doc_reader.Application.Contracts;

public interface ISearchCandidateReranker
{
    IReadOnlyList<SearchCandidate> Rerank(string query, IReadOnlyList<SearchCandidate> candidates, CancellationToken token);
}
