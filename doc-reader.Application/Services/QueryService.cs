using doc_reader.Application.DTO.Chats;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Contracts;

namespace doc_reader.Application.Services;

public sealed class QueryService(IAnswerGenerator answers, IDocumentLibrary library)
{
    public IReadOnlyList<string> SupportedExtensions => library.SupportedExtensions;

    public async Task<QueryResponse> QueryAsync(string prompt, bool useDocuments, CancellationToken token)
    {
        if (!useDocuments)
            return new QueryResponse(await answers.QueryModelAsync(prompt, token), false, 0, Array.Empty<string>());
        var documents = await library.LoadAsync(token);
        if (documents.Count == 0)
            throw new NoReadableDocumentsException("No readable documents were found in the documents directory.");
        var answer = await answers.QueryDocumentsAsync(prompt, documents, token);
        return new QueryResponse(answer, true, documents.Count, documents.Select(document => document.Source).ToArray());
    }
}
