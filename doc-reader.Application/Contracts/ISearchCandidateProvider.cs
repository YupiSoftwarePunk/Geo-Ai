using doc_reader.Application.Models;

namespace doc_reader.Application.Contracts;

public interface ISearchCandidateProvider
{
    Task<IReadOnlyList<SearchCandidate>> SearchAsync(string query, IReadOnlyList<SourceDocument> authorizedDocuments, CancellationToken token);
}
