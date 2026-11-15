using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Application.Options;

namespace doc_reader.Application.Services;

public sealed class GeologicalDraftGenerationService(IAgentMessageStore agents, IAgentDocumentLibrary documents,
    IGenerationAccessValidator access, ICurrentUser user, IGeologicalDraftInspector inspector, GeologicalDraftLimits limits,
    ISamplingContextStore samplingContexts, IToolAccessValidator tools, SamplingAnalysisService sampling,
    IGeologicalDraftSummarizer summarizer, PromptInputLimits? inputLimits = null)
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

    private static readonly (string Title, string Question, Regex Pattern) Features =
        ("Геологические особенности и фации", "Какие особенности пород и фаций указаны?", new(@"геолог\p{L}*|пород\p{L}*|фаци\p{L}*|facies|litholog\p{L}*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking));
    private static readonly (string Title, string Question, Regex Pattern) Structure =
        ("Структура месторождения", "Какие структурные особенности приведены?", new(@"структур\p{L}*|разлом\p{L}*|складк\p{L}*|structure|fault", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking));
    private static readonly (string Title, string Question, Regex Pattern) Methodology =
        ("Методика исследований", "Какая методика исследований использована?", new(@"методик\p{L}*|метод\p{L}*|исследован\p{L}*|methodolog\p{L}*|method", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking));
    private static readonly Regex Numbers = new(@"[-+]?\d+(?:[.,]\d+)?", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public async Task<GeologicalDraft?> GenerateAsync(Guid chatId, GeologicalDraftRequest request, CancellationToken token)
    {
        if (limits.MaxDocuments is null or <= 0 || limits.MaxFragments is null or <= 0 || limits.MaxCharacters is null or <= 0)
            throw new FeatureNotConfiguredException();
        if (request is null || request.Goal is not ("summary" or "description" or "report") || request.DocumentIds is null ||
            request.DocumentIds.Count == 0 || request.DocumentIds.Count > limits.MaxDocuments ||
            request.DocumentIds.Any(id => id == Guid.Empty) || request.DocumentIds.Distinct().Count() != request.DocumentIds.Count)
            throw new ArgumentException("Invalid geological draft request.");
        var conversation = await agents.FindExecutableAsync(user.UserId, chatId, token);
        if (conversation is null) return null;
        var version = conversation.Version;
        await access.ValidateAgentAsync(user.UserId, user.SessionId, chatId, version.Id, token);
        if (request.Goal == "summary")
            inputLimits?.Validate("", version.ContextTokens, version.MaxOutputTokens);
        var corpus = await documents.LoadSelectedAsync(version.Id, request.DocumentIds, limits.MaxFragments.Value,
            limits.MaxCharacters.Value, token);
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
        var template = request.Goal switch
        {
            "description" => new[] { Features, Sections[1], Sections[2], Sections[3] },
            "report" => new[] { Features, Structure, Methodology, Sections[0], Sections[1], Sections[2], Sections[3] },
            _ => Sections
        };
        async Task Validate(CancellationToken cancellation)
        {
            await access.ValidateAgentAsync(user.UserId, user.SessionId, chatId, version.Id, cancellation);
            await documents.ValidateAsync(version.Id, selected, cancellation);
        }
        foreach (var section in template)
        {
            var candidates = facts.Where(item => section.Pattern.IsMatch(item.Text)).ToArray();
            var diagnostic = conflictingVersions ? "В выбранных источниках обнаружены несовместимые версии документа." :
                candidates.Length == 0 ? Missing : inspector.Check(section.Question, candidates);
            GeologicalDraftStatement[] statements = [];
            if (diagnostic is null && request.Goal == "summary")
            {
                await Validate(token);
                var settings = new AgentGenerationSettings(version.Model, version.SystemInstructions, version.ResponseFormat,
                    version.ContextTokens, version.Temperature, version.MaxOutputTokens, version.RequiresDocumentGrounding);
                var synthesis = await summarizer.SynthesizeAsync(settings, section.Question, candidates, selected, Validate, token);
                await Validate(token);
                if (synthesis is null || string.IsNullOrWhiteSpace(synthesis.Text) || synthesis.Evidence.Count == 0)
                    diagnostic = "Не удалось проверить смысловое резюме этого раздела.";
                else
                {
                    var verified = new List<GeologicalDraftEvidence>();
                    foreach (var (id, quote) in synthesis.Evidence)
                    {
                        var source = candidates.SingleOrDefault(candidate => candidate.Citation.FragmentId == id);
                        if (source is null || string.IsNullOrWhiteSpace(quote) || !source.Text.Contains(quote, StringComparison.Ordinal))
                            throw new InvalidOperationException("Draft summary contains an unverified citation.");
                        verified.Add(new(quote, source.Citation));
                    }
                    var supportedNumbers = verified.SelectMany(item => Numbers.Matches(item.Text).Select(match => match.Value.Replace(',', '.'))).ToHashSet(StringComparer.Ordinal);
                    if (Numbers.Matches(synthesis.Text).Any(match => !supportedNumbers.Contains(match.Value.Replace(',', '.'))))
                        diagnostic = "Резюме содержит число, отсутствующее в проверенных выдержках.";
                    else
                    {
                        diagnostic = inspector.Check(section.Question, verified);
                        if (diagnostic is null)
                        {
                            var citations = verified.Select(item => item.Citation).Distinct().ToArray();
                            statements = [new GeologicalDraftStatement(synthesis.Text, citations[0]) { Citations = citations }];
                        }
                    }
                }
            }
            else if (diagnostic is null) statements = candidates.Select(item => new GeologicalDraftStatement(item.Text, item.Citation)).ToArray();
            sections.Add(new(section.Title, statements, diagnostic is null ? null : Missing,
                diagnostic is null ? [Review] : [Review, diagnostic]));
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
        if (request.Goal == "report")
            sections.Add(new("Программный анализ опробования", [], analysis is null ? Missing : null,
                analysis is null ? [Review, "Подтверждённый расчёт не выбран."] : [Review, "Расчёт и исходные ячейки приведены в samplingAnalysis."]));
        await documents.ValidateAsync(version.Id, selected, token);
        await access.ValidateAgentAsync(user.UserId, user.SessionId, chatId, version.Id, token);
        return new(request.Goal, sections, analysis,
            ["Синтез и выдержки требуют проверки по источникам; их применимость, актуальность и полнота не установлены.",
             "Черновик не является утверждённым геологическим документом."], true);
    }
}
