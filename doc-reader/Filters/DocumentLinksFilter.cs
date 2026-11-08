using doc_reader.Api.Controllers;
using doc_reader.Application.DTO.Chats;
using doc_reader.Application.DTO.Documents;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.WebUtilities;

namespace doc_reader.Api.Filters;

// Application returns authorized document IDs; only the HTTP layer constructs route URLs.
public sealed class DocumentLinksFilter(LinkGenerator routes) : IResultFilter
{
    public void OnResultExecuting(ResultExecutingContext context)
    {
        if (context.Result is not ObjectResult result) return;
        result.Value = result.Value switch
        {
            ChatMessageResponse message => WithLinks(routes, context.HttpContext, message),
            QueryResponse query => query with { DocumentLinks = Links(routes, context.HttpContext, query.DocumentLinks) },
            IReadOnlyList<ChatMessageResponse> messages => messages.Select(message => WithLinks(routes, context.HttpContext, message)).ToArray(),
            _ => result.Value
        };

    }

    public static ChatMessageResponse WithLinks(LinkGenerator routes, HttpContext context, ChatMessageResponse message) =>
        message with { DocumentLinks = Links(routes, context, message.DocumentLinks) };

    private static IReadOnlyList<DocumentLinkResponse> Links(LinkGenerator routes, HttpContext context, IReadOnlyList<DocumentLinkResponse> links) =>
        links.Select(link =>
        {
            var path = routes.GetPathByAction(context, nameof(DocumentsController.Download), "Documents", new { documentId = link.DocumentId })
                ?? throw new InvalidOperationException("The document download route is not registered.");
            if (link.Fragments.Count == 0) return link with { DownloadUrl = path };
            var version = link.Fragments[0];
            if (link.Fragments.Any(fragment => fragment.ContentHash != version.ContentHash || fragment.ExtractionKey != version.ExtractionKey))
                throw new InvalidOperationException("Document citations have inconsistent versions.");
            return link with
            {
                DownloadUrl = QueryHelpers.AddQueryString(path, new Dictionary<string, string?>
                { ["contentHash"] = version.ContentHash, ["extractionKey"] = version.ExtractionKey ?? "none" })
            };
        }).ToArray();
    public void OnResultExecuted(ResultExecutedContext context) { }
}
