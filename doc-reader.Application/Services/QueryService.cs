using doc_reader.Application.DTO.Chats;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Contracts;
using doc_reader.Application.Options;

namespace doc_reader.Application.Services;

public sealed class QueryService(IAnswerGenerator answers, IDocumentLibrary library, ICurrentUser currentUser, IGenerationAccessValidator access, IInferenceExecutor executor, PromptInputLimits? inputLimits = null)
{
    public IReadOnlyList<string> SupportedExtensions => library.SupportedExtensions;

    public Task<QueryResponse> QueryAsync(string prompt, bool useDocuments, CancellationToken token)
    {
        (inputLimits ?? throw new FeatureNotConfiguredException()).Validate(prompt);
        return executor.ExecuteAsync(cancellation => QueryCoreAsync(prompt, useDocuments, cancellation), token);
    }

    private async Task<QueryResponse> QueryCoreAsync(string prompt, bool useDocuments, CancellationToken token)
    {
        await access.ValidateAsync(currentUser.UserId, currentUser.SessionId, null, token);
        if (!useDocuments)
        {
            var text = await answers.QueryModelAsync(prompt, token, ValidateIdentity);
            await ValidateIdentity(token);
            return new QueryResponse(text, false, 0, Array.Empty<string>());
        }
        var documents = await library.LoadAsync(token);
        if (documents.Count == 0)
            throw new NoReadableDocumentsException("No readable documents were found in the documents directory.");
        async Task Validate(CancellationToken cancellation)
        {
            await ValidateIdentity(cancellation);
            await library.ValidateAsync(documents, cancellation);
        }
        await Validate(token);
        var answer = await answers.AnswerInConversationAsync(prompt, [], true, documents, cancellationToken: token, validateAccess: Validate);
        await Validate(token);
        if (answer.Sources.Any(source => !documents.Any(document => document.Source == source))) throw new ResourceAccessDeniedException();
        return new QueryResponse(answer.Answer, answer.UsedDocuments, answer.DocumentsSearched, answer.Sources.Select(DocumentLinks.DisplayName).ToArray())
        { DocumentLinks = DocumentLinks.FromSources(answer.Sources, documents, answer.Fragments) };
    }

    private Task ValidateIdentity(CancellationToken token) => access.ValidateAsync(currentUser.UserId, currentUser.SessionId, null, token);
}
