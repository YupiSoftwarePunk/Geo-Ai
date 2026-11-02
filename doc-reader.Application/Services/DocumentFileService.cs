using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Documents;
using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Application.Options;

namespace doc_reader.Application.Services;

public sealed class DocumentFileService(IDocumentCatalogStore authorization, IDocumentFileCatalog files, PaginationOptions pagination)
{
    public async Task<PageResult<ServerDocumentFileResponse>> ListAsync(Guid actorId, ListPageRequest page, CancellationToken token)
    {
        await AuthorizeAsync(actorId, token);
        var limit = pagination.GetLimit(page.Limit);
        var entries = await files.ListAsync(page.Offset, limit + 1, token);
        await AuthorizeAsync(actorId, token);
        return PageResult.FromOffset(entries, limit, page.Offset);
    }

    public async Task<DocumentFileSelection> ResolveForRegistrationAsync(Guid actorId, string sourceFileId, CancellationToken token)
    {
        await AuthorizeAsync(actorId, token);
        var selection = await files.ResolveAsync(sourceFileId, token);
        await AuthorizeAsync(actorId, token);
        return selection;
    }

    private async Task AuthorizeAsync(Guid actorId, CancellationToken token)
    { if (!await authorization.IsSystemAdministratorAsync(actorId, token)) throw new ResourceAccessDeniedException(); }
}
