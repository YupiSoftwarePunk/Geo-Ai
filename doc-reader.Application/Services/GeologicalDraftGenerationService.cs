using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;

namespace doc_reader.Application.Services;

public sealed class GeologicalDraftGenerationService(IAgentMessageStore agents, IAgentDocumentLibrary documents,
    IGenerationAccessValidator access, ICurrentUser user, IGeologicalDraftInspector inspector, GeologicalDraftLimits limits,
    ISamplingContextStore samplingContexts, IToolAccessValidator tools, SamplingAnalysisService sampling)
{
    private const string Missing = "[ДАННЫЕ ОТСУТСТВУЮТ — ТРЕБУЕТСЯ ДОПОЛНИТЕЛЬНЫЙ ИСТОЧНИК]";
    private const string Review = "[ТРЕБУЕТ ПРОВЕРКИ СПЕЦИАЛИСТОМ]";
    private static readonly (string Title, string Question, Regex Pattern)[] Sections =
    [
        ("Запасы и ресурсы", "Каковы запасы?", new(@"запас\p{L}*|ресурс\p{L}*|reserves?|resources?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)),
        ("Координаты", "Какие координаты?", new(@"координат\p{L}*|широт\p{L}*|долгот\p{L}*|coordinates?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)),
        ("Интервалы опробования", "Какой интервал глубины?", new(@"интервал\p{L}*|глубин\p{L}*|керн\p{L}*|depth", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)),
        ("Результаты опробования", "Какое содержание?", new(@"содержани\p{L}*|концентрац\p{L}*|\bgrade\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking))
    ];

    public async Task<GeologicalDraft?> GenerateAsync(Guid chatId, GeologicalDraftRequest request, CancellationToken token)
    {
        if (limits.MaxDocuments is null or <= 0 || limits.MaxFragments is null or <= 0 || limits.MaxCharacters is null or <= 0)
            throw new InvalidOperationException("Geological draft limits are not configured.");
        if (request is null || request.Goal is not ("summary" or "description" or "report") || request.DocumentIds is null ||
            request.DocumentIds.Count == 0 || request.DocumentIds.Count > limits.MaxDocuments ||
            request.DocumentIds.Any(id => id == Guid.Empty) || request.DocumentIds.Distinct().Count() != request.DocumentIds.Count)
            throw new ArgumentException("Invalid geological draft request.");
        var conversation = await agents.FindExecutableAsync(user.UserId, chatId, token);
        if (conversation is null) return null;
        var version = conversation.Version;
        await access.ValidateAgentAsync(user.UserId, user.SessionId, chatId, version.Id, token);
        var corpus = await documents.LoadAsync(version.Id, token);
        var selected = corpus.Where(document => document.DocumentId is Guid id && request.DocumentIds.Contains(id))
            .Select(document => document with { RequireExtractionKey = true }).ToArray();
        if (selected.Length != request.DocumentIds.Count) throw new ResourceAccessDeniedException();
        await documents.ValidateAsync(version.Id, selected, token);
        var facts = new List<GeologicalDraftEvidence>(); long characters = 0;
        foreach (var document in selected)
        {
            if (document.DocumentId is not Guid id || string.IsNullOrWhiteSpace(document.ContentHash)) throw new ResourceAccessDeniedException();
            foreach (var fragment in document.Fragments ?? [])
            {
                if (fragment.FragmentId is not Guid fragmentId || fragmentId == Guid.Empty || string.IsNullOrWhiteSpace(fragment.Text)) continue;
                characters += fragment.Text.Length;
                if (facts.Count >= limits.MaxFragments || characters > limits.MaxCharacters) throw new ArgumentException("Geological draft input exceeds configured limits.");
                var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(fragment.Text)));
                facts.Add(new(fragment.Text, new(id, fragmentId, document.ContentHash, hash, fragment.Ordinal,
                    fragment.Page, fragment.Section, document.ExtractionKey)));
            }
        }
        var conflictingVersions = selected.Where(document => document.VersionFamilyId.HasValue)
            .GroupBy(document => document.VersionFamilyId!.Value)
            .Any(group => group.Select(document => document.ContentHash).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any());
        var sections = new List<GeologicalDraftSection>();
        foreach (var section in Sections)
        {
            var candidates = facts.Where(item => section.Pattern.IsMatch(item.Text)).ToArray();
            var diagnostic = conflictingVersions ? "В выбранных источниках обнаружены несовместимые версии документа." :
                candidates.Length == 0 ? Missing : inspector.Check(section.Question, candidates);
            sections.Add(new(section.Title, diagnostic is null
                ? candidates.Select(item => new GeologicalDraftStatement(item.Text, item.Citation)).ToArray() : [],
                diagnostic is null ? null : Missing, diagnostic is null ? [Review] : [Review, diagnostic]));
        }
        SamplingAnalysisResult? analysis = null;
        if (request.IncludeSamplingAnalysis)
        {
            await tools.ValidateAsync(user.UserId, user.SessionId, chatId, "sampling_analysis", token);
            var saved = await samplingContexts.ReadAsync(user.UserId, chatId, token) ?? throw new ArgumentException("Confirmed sampling result is unavailable.");
            var document = selected.SingleOrDefault(item => item.DocumentId == saved.DocumentId &&
                string.Equals(item.ContentHash, saved.ContentHash, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(item.ExtractionKey, saved.ExtractionKey, StringComparison.Ordinal)) ?? throw new ResourceAccessDeniedException();
            var stored = saved.Result.Deserialize<SamplingAnalysisResult>(new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))
                ?? throw new ArgumentException("Confirmed sampling result is invalid.");
            analysis = await sampling.AnalyzeAsync(user.UserId, stored.Criteria, token);
            if (analysis.ExtractionKey != document.ExtractionKey) throw new ResourceAccessDeniedException();
            await tools.ValidateAsync(user.UserId, user.SessionId, chatId, "sampling_analysis", token);
        }
        await documents.ValidateAsync(version.Id, selected, token);
        await access.ValidateAgentAsync(user.UserId, user.SessionId, chatId, version.Id, token);
        return new(request.Goal, sections, analysis,
            ["Выдержки приведены дословно; их применимость, актуальность и полнота не установлены.",
             "Черновик не является утверждённым геологическим документом."], true);
    }
}
