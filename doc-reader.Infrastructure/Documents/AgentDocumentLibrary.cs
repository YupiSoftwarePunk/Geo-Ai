using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Domain.Entities;

namespace doc_reader.Infrastructure.Documents;

public sealed class AgentDocumentLibrary(IAgentDocumentStore store, IDocumentContentReader reader, IDocumentLibrary library,
    ICurrentUser currentUser, IDocumentCatalogStore catalog, IDocumentFileReader files) : IAgentDocumentLibrary
{
    public async Task<IReadOnlyList<SourceDocument>> LoadAsync(Guid versionId, CancellationToken token)
    {
        var rows = await store.ReadableAsync(currentUser.UserId, versionId, token);
        if (rows.Count == 0) throw new ResourceAccessDeniedException();
        var result = new List<SourceDocument>();
        foreach (var row in rows)
        {
            var metadata = new SourceDocument(row.RelativePath, "", row.Id, row.ContentHash, row.AccessVersion, currentUser.UserId);
            await ValidateAsync(versionId, [metadata], token);
            var document = await SourceDocumentReader.ReadAsync(row, currentUser.UserId, catalog, reader, token);
            if (document is not null) result.Add(document);
        }
        await ValidateAsync(versionId, result, token);
        return result;
    }

    public async Task<IReadOnlyList<SourceDocument>> LoadSelectedAsync(Guid versionId, IReadOnlyCollection<Guid> ids,
        int maxFragments, int maxCharacters, CancellationToken token)
    {
        var rows = await store.ReadSelectedAsync(currentUser.UserId, versionId, ids, token);
        if (rows.Count != ids.Count) throw new ResourceAccessDeniedException();
        var result = new List<SourceDocument>(rows.Count);
        foreach (var row in rows)
        {
            if (row.ExtractionKey is null) throw new ResourceAccessDeniedException();
            var fragments = await catalog.ReadFragmentsBoundedAsync(currentUser.UserId, row.Id, maxFragments, maxCharacters, token);
            if (fragments.Count == 0) throw new ResourceAccessDeniedException();
            if (await files.ReadHashAsync(row.RelativePath, token) != row.ContentHash) throw new ResourceAccessDeniedException();
            maxFragments -= fragments.Count;
            foreach (var fragment in fragments) maxCharacters -= fragment.Text.Length;
            var source = new SourceDocument(row.RelativePath, "", row.Id, row.ContentHash, row.AccessVersion,
                currentUser.UserId, fragments.Select(fragment => new SourceFragment(fragment.Text, fragment.Ordinal,
                    fragment.Id, fragment.Page, fragment.Section, fragment.Origin)).ToArray(),
                row.ExtractionKey, row.ModifiedAtUtc, RequireExtractionKey: true, VersionFamilyId: row.VersionFamilyId);
            result.Add(source);
        }
        await ValidateAsync(versionId, result, token);
        return result;
    }
    public Task ValidateAsync(Guid versionId, IReadOnlyList<SourceDocument> documents, CancellationToken token) => store.ValidateAsync(currentUser.UserId, versionId, documents, token);
    public async Task ValidateHistoryAsync(Guid versionId, IReadOnlyList<ChatMessage> messages, CancellationToken token)
    {
        await library.EnsureHistoryReadableAsync(messages, token);
        await store.EnsureReadableAsync(currentUser.UserId, versionId, messages.SelectMany(message => message.DocumentReferences).Select(reference => reference.DocumentId).ToArray(), token);
    }
    public async Task<IReadOnlyList<ChatMessage>> FilterHistoryAsync(Guid versionId, IReadOnlyList<ChatMessage> messages, CancellationToken token)
    {
        var result = new List<ChatMessage>();
        foreach (var message in await library.FilterHistoryAsync(messages, token))
        {
            try { await ValidateHistoryAsync(versionId, [message], token); result.Add(message); }
            catch (ResourceAccessDeniedException) { }
        }
        return result;
    }
}
