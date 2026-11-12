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
        public Fixture(string text)
        {
            var version = new AgentVersion();
            Documents = new FakeDocuments([new("report.txt", text, DocumentId, new string('a', 64), Fragments: [new(text, 0, FragmentId, 4, "Отчёт")])]);
            Service = new GeologicalDraftGenerationService(new FakeAgents(Chat, version), Documents, new Access(), new User(),
                new GeologicalDraftInspector(), new(2, 10, 4096), null!, null!, null!);
        }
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
        public Task ValidateAsync(Guid versionId, IReadOnlyList<SourceDocument> documents, CancellationToken token)
        { if (++Validations > 1 && RevokeAfterFirstValidation) throw new ResourceAccessDeniedException(); return Task.CompletedTask; }
        public Task ValidateHistoryAsync(Guid versionId, IReadOnlyList<ChatMessage> messages, CancellationToken token) => Task.CompletedTask;
        public Task<IReadOnlyList<ChatMessage>> FilterHistoryAsync(Guid versionId, IReadOnlyList<ChatMessage> messages, CancellationToken token) => Task.FromResult(messages);
    }
}
