using doc_reader.Application.DTO.Documents;
using doc_reader.Application.Exceptions;

namespace doc_reader.Application.Services;

public sealed class DocumentRegistrationService(DocumentFileService files, DocumentCatalogService documents)
{
    public async Task<DocumentAdministrationResponse> RegisterAsync(Guid actorId, RegisterDocumentRequest request, string requestId, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.SourceFileId) || request.KnowledgeSourceIds is null || request.Access?.UserIds is null || request.Access.GroupIds is null ||
            request.VersionFamilyId == Guid.Empty || request.KnowledgeSourceIds.Concat(request.Access.UserIds).Concat(request.Access.GroupIds).Any(id => id == Guid.Empty))
            throw new ArgumentException("Invalid document registration request.");
        var selection = await files.ResolveForRegistrationAsync(actorId, request.SourceFileId, token);
        var document = await documents.RegisterSelectedAsync(actorId, selection, request.Access.UserIds.Distinct().Order().ToArray(),
            request.Access.GroupIds.Distinct().Order().ToArray(), request.KnowledgeSourceIds.Distinct().Order().ToArray(), requestId, token, request.VersionFamilyId);
        return await documents.GetAdministrationAsync(actorId, document.Id, token) ?? throw new ResourceAccessDeniedException();
    }
}
