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
        await library.ValidateAsync(documents, token);
        var answer = await answers.AnswerInConversationAsync(prompt, [], true, documents, cancellationToken: token);
        await library.ValidateAsync(documents, token);
        if (answer.Sources.Any(source => !documents.Any(document => document.Source == source))) throw new ResourceAccessDeniedException();
        return new QueryResponse(answer.Answer, true, documents.Count, answer.Sources.Select(DocumentLinks.DisplayName).ToArray())
        { DocumentLinks = DocumentLinks.FromSources(answer.Sources, documents) };
    }
}
