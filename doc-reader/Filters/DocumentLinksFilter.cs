using doc_reader.Api.Controllers;
using doc_reader.Application.DTO.Chats;
using doc_reader.Application.DTO.Documents;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace doc_reader.Api.Filters;

// Application returns authorized document IDs; only the HTTP layer constructs route URLs.
public sealed class DocumentLinksFilter(LinkGenerator routes) : IResultFilter
{
    public void OnResultExecuting(ResultExecutingContext context)
    {
        if (context.Result is not ObjectResult result) return;
        result.Value = result.Value switch
        {
            ChatMessageResponse message => WithLinks(message),
            QueryResponse query => query with { DocumentLinks = Links(query.DocumentLinks) },
            IReadOnlyList<ChatMessageResponse> messages => messages.Select(WithLinks).ToArray(),
            _ => result.Value
        };

        ChatMessageResponse WithLinks(ChatMessageResponse message) => message with { DocumentLinks = Links(message.DocumentLinks) };
        IReadOnlyList<DocumentLinkResponse> Links(IReadOnlyList<DocumentLinkResponse> links) => links.Select(link => link with
        {
            DownloadUrl = routes.GetPathByAction(context.HttpContext, nameof(DocumentsController.Download), "Documents", new { documentId = link.DocumentId })
                ?? throw new InvalidOperationException("The document download route is not registered.")
        }).ToArray();
    }

    public void OnResultExecuted(ResultExecutedContext context) { }
}
