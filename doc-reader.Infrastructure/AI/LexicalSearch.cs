using System.Text.RegularExpressions;
using doc_reader.Application.Contracts;
using doc_reader.Application.Models;

namespace doc_reader.Infrastructure.AI;

// Exact Unicode word matching; intentionally no stemming, external model or network.
internal sealed class LexicalSearch(Func<SourceDocument, IReadOnlyList<SearchCandidate>> candidates, int limit) : ISearchCandidateProvider, ISearchCandidateReranker
{
    private static HashSet<string> Terms(string text) => Regex.Matches(text.ToLowerInvariant(), @"[\p{L}\p{N}]+")
        .Select(match => match.Value).ToHashSet(StringComparer.Ordinal);

    public Task<IReadOnlyList<SearchCandidate>> SearchAsync(string query, IReadOnlyList<SourceDocument> authorizedDocuments, CancellationToken token)
    {
        var terms = Terms(query);
        if (terms.Count == 0) return Task.FromResult<IReadOnlyList<SearchCandidate>>([]);
        var result = new List<(SearchCandidate Candidate, int Score, int Order)>();
        foreach (var document in authorizedDocuments)
            foreach (var candidate in candidates(document))
            {
                token.ThrowIfCancellationRequested();
                var score = Terms(candidate.Text).Count(terms.Contains);
                if (score > 0) result.Add((candidate, score, result.Count));
            }
        return Task.FromResult<IReadOnlyList<SearchCandidate>>(result.OrderByDescending(item => item.Score)
            .ThenBy(item => item.Order).Take(limit).Select(item => item.Candidate).ToArray());
    }

    public IReadOnlyList<SearchCandidate> Rerank(string query, IReadOnlyList<SearchCandidate> candidates, CancellationToken token)
    {
        var terms = Terms(query);
        return candidates.Select((candidate, order) =>
        {
            token.ThrowIfCancellationRequested();
            return (candidate, order, score: Terms(candidate.Text).Count(terms.Contains));
        }).OrderByDescending(item => item.score).ThenBy(item => item.order).Select(item => item.candidate).ToArray();
    }
}
