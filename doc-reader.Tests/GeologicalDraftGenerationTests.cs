using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.AI;
using Xunit;

namespace doc_reader.Tests;

public sealed class GeologicalDraftGenerationTests
{
    [Theory]
    [InlineData("summary")]
    [InlineData("report")]
    public async Task DraftUsesOnlySelectedDocumentWithTraceableEvidenceAndMissingPlaceholders(string goal)
    {
        var fixture = new Fixture("Запасы: 10 т");
        var draft = await fixture.Service.GenerateAsync(fixture.Chat.Id, new(goal, [fixture.DocumentId]), default);
        Assert.NotNull(draft);
        var reserves = draft.Sections.Single(section => section.Title == "Запасы и ресурсы");
        var fact = Assert.Single(reserves.Statements);
        Assert.Equal("Запасы: 10 т", fact.Text);
        Assert.Equal(fixture.DocumentId, fact.Citation.DocumentId);
        Assert.Equal(fixture.FragmentId, fact.Citation.FragmentId);
        Assert.Equal(64, fact.Citation.FragmentHash.Length);
        Assert.Equal(4, fact.Citation.Page);
        Assert.All(draft.Sections.Where(section => section != reserves), section =>
        {
            Assert.Empty(section.Statements);
            Assert.Contains("ДАННЫЕ ОТСУТСТВУЮТ", section.Placeholder);
        });
        Assert.True(draft.RequiresSpecialistReview);
        Assert.All(draft.Sections, section => Assert.Contains(section.Warnings, warning => warning.Contains("ТРЕБУЕТ ПРОВЕРКИ")));
        Assert.True(fixture.Documents.Validations >= 2);
    }

    [Fact]
    public async Task SummarySelectsTraceableExcerptAndReportKeepsFullSource()
    {
        var fixture = new Fixture("Запасы: 10 т. Дополнительная исходная строка.", new BriefSummarizer());
        var summary = (await fixture.Service.GenerateAsync(fixture.Chat.Id, new("summary", [fixture.DocumentId]), default))!;
        var report = (await fixture.Service.GenerateAsync(fixture.Chat.Id, new("report", [fixture.DocumentId]), default))!;
        var shortFact = Assert.Single(summary.Sections.Single(section => section.Title == "Запасы и ресурсы").Statements);
        var fullFact = Assert.Single(report.Sections.Single(section => section.Title == "Запасы и ресурсы").Statements);
        Assert.Equal("Запасы: 10 т", shortFact.Text);
        Assert.Equal("Запасы: 10 т. Дополнительная исходная строка.", fullFact.Text);
        Assert.Equal(fullFact.Citation, shortFact.Citation);
    }

    [Fact]
    public async Task DescriptionAndReportHaveDifferentDomainSections()
    {
        var fixture = new Fixture("Запасы: 10 т");
        var description = (await fixture.Service.GenerateAsync(fixture.Chat.Id, new("description", [fixture.DocumentId]), default))!;
        var report = (await fixture.Service.GenerateAsync(fixture.Chat.Id, new("report", [fixture.DocumentId]), default))!;
        Assert.Contains(report.Sections, section => section.Title == "Методика исследований");
        Assert.Contains(report.Sections, section => section.Title == "Структура месторождения");
        Assert.Contains(report.Sections, section => section.Title == "Программный анализ опробования");
        Assert.DoesNotContain(description.Sections, section => section.Title == "Методика исследований");
        Assert.Contains(description.Sections, section => section.Title == "Геологические особенности и фации");
    }

    [Fact]
    public async Task SemanticSummaryIsLinkedToVerifiedSourceAndUnsupportedNumbersAreSuppressed()
    {
        var fixture = new Fixture("Запасы: 10 т", new NarrativeSummarizer());
        var draft = (await fixture.Service.GenerateAsync(fixture.Chat.Id, new("summary", [fixture.DocumentId]), default))!;
        var fact = Assert.Single(draft.Sections.Single(section => section.Title == "Запасы и ресурсы").Statements);
        Assert.Equal("Указанный объём запасов составляет 10 т.", fact.Text);
        Assert.Equal(fixture.FragmentId, Assert.Single(fact.Citations).FragmentId);
        var unsafeFixture = new Fixture("Запасы: 10 т", new NarrativeSummarizer { Fabricate = true });
        var rejected = (await unsafeFixture.Service.GenerateAsync(unsafeFixture.Chat.Id, new("summary", [unsafeFixture.DocumentId]), default))!;
        var section = rejected.Sections.Single(item => item.Title == "Запасы и ресурсы");
        Assert.Empty(section.Statements);
        Assert.Contains("ДАННЫЕ ОТСУТСТВУЮТ", section.Placeholder);
    }

    [Fact]
    public async Task AlteredSummaryQuoteIsNeverReturned()
    {
        var fixture = new Fixture("Запасы: 10 т", new BriefSummarizer { Alter = true });
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.GenerateAsync(fixture.Chat.Id, new("summary", [fixture.DocumentId]), default));
    }

    [Fact]
    public async Task ConflictingValuesNeverBecomeDraftFacts()
    {
        var fixture = new Fixture("Запасы: 10 т\nЗапасы: 20 кг");
        var draft = (await fixture.Service.GenerateAsync(fixture.Chat.Id, new("report", [fixture.DocumentId]), default))!;
        var section = draft.Sections.Single(item => item.Title == "Запасы и ресурсы");
        Assert.Empty(section.Statements);
        Assert.Contains(section.Warnings, warning => warning.Contains("неоднозначные единицы"));
    }

    [Fact]
    public async Task UnassignedDocumentAndChangedAccessAreRejected()
    {
        var fixture = new Fixture("Запасы: 10 т");
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => fixture.Service.GenerateAsync(fixture.Chat.Id, new("report", [Guid.NewGuid()]), default));
        fixture.Documents.RevokeAfterFirstValidation = true;
        fixture.Documents.Validations = 0;
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => fixture.Service.GenerateAsync(fixture.Chat.Id, new("report", [fixture.DocumentId]), default));
    }

    private sealed class Fixture
    {
        public Guid DocumentId { get; } = Guid.NewGuid();
        public Guid FragmentId { get; } = Guid.NewGuid();
        public Chat Chat { get; } = new();
        public FakeDocuments Documents { get; }
        public GeologicalDraftGenerationService Service { get; }
        public Fixture(string text, IGeologicalDraftSummarizer? summarizer = null)
        {
            var version = new AgentVersion();
            Documents = new FakeDocuments([new("report.txt", text, DocumentId, new string('a', 64), Fragments: [new(text, 0, FragmentId, 4, "Отчёт")])]);
            Service = new GeologicalDraftGenerationService(new FakeAgents(Chat, version), Documents, new Access(), new User(),
                new GeologicalDraftInspector(), new(2, 10, 4096), null!, null!, null!, summarizer ?? new Summarizer());
        }
    }
    private sealed class NarrativeSummarizer : IGeologicalDraftSummarizer
    {
        public bool Fabricate { get; init; }
        public Task<GeologicalDraftSynthesis?> SynthesizeAsync(AgentGenerationSettings settings, string question,
            IReadOnlyList<GeologicalDraftEvidence> candidates, IReadOnlyList<SourceDocument> documents,
            Func<CancellationToken, Task> validateAccess, CancellationToken token) =>
            Task.FromResult<GeologicalDraftSynthesis?>(new(Fabricate ? "Запасы составляют 999 т." : "Указанный объём запасов составляет 10 т.",
                [(candidates[0].Citation.FragmentId, "Запасы: 10 т")]));
        public Task<IReadOnlyList<(Guid FragmentId, string Quote)>?> SelectAsync(AgentGenerationSettings settings, string question,
            IReadOnlyList<GeologicalDraftEvidence> candidates, IReadOnlyList<SourceDocument> documents,
            Func<CancellationToken, Task> validateAccess, CancellationToken token) => Task.FromResult<IReadOnlyList<(Guid, string)>?>(null);
    }
    private sealed class BriefSummarizer : IGeologicalDraftSummarizer
    {
        public bool Alter { get; init; }
        public Task<GeologicalDraftSynthesis?> SynthesizeAsync(AgentGenerationSettings settings, string question,
            IReadOnlyList<GeologicalDraftEvidence> candidates, IReadOnlyList<SourceDocument> documents,
            Func<CancellationToken, Task> validateAccess, CancellationToken token) =>
            Task.FromResult<GeologicalDraftSynthesis?>(new(Alter ? "Запасы: 999 т" : "Запасы: 10 т",
                [(candidates[0].Citation.FragmentId, Alter ? "Запасы: 999 т" : "Запасы: 10 т")]));
        public Task<IReadOnlyList<(Guid FragmentId, string Quote)>?> SelectAsync(AgentGenerationSettings settings, string question,
            IReadOnlyList<GeologicalDraftEvidence> candidates, IReadOnlyList<SourceDocument> documents,
            Func<CancellationToken, Task> validateAccess, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<(Guid, string)>?>([(candidates[0].Citation.FragmentId, Alter ? "Запасы: 999 т" : "Запасы: 10 т")]);
    }
    private sealed class Summarizer : IGeologicalDraftSummarizer
    {
        public Task<GeologicalDraftSynthesis?> SynthesizeAsync(AgentGenerationSettings settings, string question,
            IReadOnlyList<GeologicalDraftEvidence> candidates, IReadOnlyList<SourceDocument> documents,
            Func<CancellationToken, Task> validateAccess, CancellationToken token) =>
            Task.FromResult<GeologicalDraftSynthesis?>(new(candidates[0].Text, [(candidates[0].Citation.FragmentId, candidates[0].Text)]));
        public Task<IReadOnlyList<(Guid FragmentId, string Quote)>?> SelectAsync(AgentGenerationSettings settings, string question,
            IReadOnlyList<GeologicalDraftEvidence> candidates, IReadOnlyList<SourceDocument> documents,
            Func<CancellationToken, Task> validateAccess, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<(Guid, string)>?>(candidates.Select(item => (item.Citation.FragmentId, item.Text)).ToArray());
    }
    private sealed class User : ICurrentUser { public Guid UserId { get; } = Guid.NewGuid(); public Guid SessionId { get; } = Guid.NewGuid(); }
    private sealed class Access : IGenerationAccessValidator
    {
        public Task ValidateAsync(Guid userId, Guid sessionId, Guid? chatId, CancellationToken token) => Task.CompletedTask;
        public Task ValidateAgentAsync(Guid userId, Guid sessionId, Guid chatId, Guid versionId, CancellationToken token) => Task.CompletedTask;
    }
    private sealed class FakeAgents(Chat chat, AgentVersion version) : IAgentMessageStore
    {
        public Task<AgentConversation?> FindExecutableAsync(Guid ownerId, Guid chatId, CancellationToken token) => Task.FromResult<AgentConversation?>(new(chat, version));
        public Task<IReadOnlyList<ChatMessage>> GetHistoryAsync(Guid ownerId, Guid chatId, long excludedId, int limit, CancellationToken token) => Task.FromResult<IReadOnlyList<ChatMessage>>([]);
        public void AddMessages(params ChatMessage[] messages) { }
        public Task SaveAsync(CancellationToken token) => Task.CompletedTask;
    }
    private sealed class FakeDocuments(IReadOnlyList<SourceDocument> source) : IAgentDocumentLibrary
    {
        public int Validations { get; set; }
        public bool RevokeAfterFirstValidation { get; set; }
        public Task<IReadOnlyList<SourceDocument>> LoadAsync(Guid versionId, CancellationToken token) => Task.FromResult(source);
        public Task<IReadOnlyList<SourceDocument>> LoadSelectedAsync(Guid versionId, IReadOnlyCollection<Guid> ids,
            int maxFragments, int maxCharacters, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<SourceDocument>>(source.Where(document => document.DocumentId is Guid id && ids.Contains(id)).ToArray());
        public Task ValidateAsync(Guid versionId, IReadOnlyList<SourceDocument> documents, CancellationToken token)
        { if (++Validations > 1 && RevokeAfterFirstValidation) throw new ResourceAccessDeniedException(); return Task.CompletedTask; }
        public Task ValidateHistoryAsync(Guid versionId, IReadOnlyList<ChatMessage> messages, CancellationToken token) => Task.CompletedTask;
        public Task<IReadOnlyList<ChatMessage>> FilterHistoryAsync(Guid versionId, IReadOnlyList<ChatMessage> messages, CancellationToken token) => Task.FromResult(messages);
    }
}
