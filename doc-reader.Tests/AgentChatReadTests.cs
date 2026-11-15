using System.Net;
using System.Net.Http.Json;
using doc_reader.Api.Fixtures;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Chats;
using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.Options;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using TestHost = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

public sealed class AgentChatReadTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChatDetailAdvertisesSamplingOnlyWhenToolAccessIsGranted(bool allowed)
    {
        var store = new RevokingStore();
        var service = new AgentChatService(store, new ApplicationServicesTests.State(),
            new ApplicationServicesTests.FakeDocuments(), PaginationOptions.Default, new EmptyAgentDocuments(),
            new AllowGenerationAccess(), toolAccess: new SamplingAccess(store.Chat.Id, allowed));

        var chat = await service.GetAsync(store.Chat.Id, default);

        Assert.NotNull(chat);
        Assert.Equal(allowed, chat.SupportsSamplingAnalysis == true);
    }

    [Fact]
    public async Task ExportWithoutConfiguredLimitsFailsBeforeHistoryRead()
    {
        var store = new RevokingStore();
        var service = new AgentChatService(store, new ApplicationServicesTests.State(), new ApplicationServicesTests.FakeDocuments(), PaginationOptions.Default, new EmptyAgentDocuments(), new AllowGenerationAccess());
        await Assert.ThrowsAsync<FeatureNotConfiguredException>(() => service.ExportAsync(store.Chat.Id, default));
        Assert.True(store.Allowed);
    }

    [Fact]
    public async Task ExportRejectsMoreMessagesThanConfiguredWithoutReturningPartialHistory()
    {
        var store = new RevokingStore { MessageCount = 2 };
        var service = new AgentChatService(store, new ApplicationServicesTests.State(), new ApplicationServicesTests.FakeDocuments(), PaginationOptions.Default, new EmptyAgentDocuments(), new AllowGenerationAccess(), exportLimits: new ChatExportLimits(1, 10000));
        await Assert.ThrowsAsync<ChatExportTooLargeException>(() => service.ExportAsync(store.Chat.Id, default));
        Assert.Equal(2, store.RequestedLimit);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExistingChatOperationsNeverReplayFixtures(bool enabled)
    {
        await using var host = await TestHost.StartAsync(configureServices: services => services.AddSingleton(new ApiFixtureOptions(enabled)));
        await host.LoginAsync("user");
        host.Client.DefaultRequestHeaders.Add("X-Fixture-Scenario", "AgentChats_Get.success");
        using var list = await host.SendAsync(HttpMethod.Get, "/api/agent-chats?limit=1");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Empty((await list.Content.ReadFromJsonAsync<AgentChatResponse[]>())!);
        var path = "/api/agent-chats/10000000-0000-0000-0000-000000000001";
        foreach (var suffix in new[] { "", "/messages", "/export" })
        {
            using var response = await host.SendAsync(HttpMethod.Get, path + suffix);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.False(response.Headers.Contains("X-API-Implementation"));
        }
        using var rename = await host.SendAsync(HttpMethod.Patch, path, """{"title":"new title"}""");
        Assert.Equal(HttpStatusCode.NotFound, rename.StatusCode);
        using var delete = await host.SendAsync(HttpMethod.Delete, path);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RevocationDuringHistoryLoadingDiscardsTheResponse(bool export)
    {
        var store = new RevokingStore();
        var service = new AgentChatService(store, new ApplicationServicesTests.State(), new ApplicationServicesTests.FakeDocuments(), PaginationOptions.Default, new EmptyAgentDocuments(), new AllowGenerationAccess(), exportLimits: new ChatExportLimits(10, 10000));
        if (export) Assert.Null(await service.ExportAsync(store.Chat.Id, default));
        else Assert.Null(await service.GetMessagesAsync(store.Chat.Id, new MessagePageRequest(), default));
        Assert.False(store.Allowed);
    }

    private sealed class SamplingAccess(Guid expectedChatId, bool allowed) : IToolAccessValidator
    {
        public Task ValidateAsync(Guid userId, Guid sessionId, Guid chatId, string toolName, CancellationToken token)
        {
            Assert.Equal(expectedChatId, chatId);
            Assert.Equal("sampling_analysis", toolName);
            return allowed ? Task.CompletedTask : Task.FromException(new ResourceAccessDeniedException());
        }
    }

    private sealed class RevokingStore : IAgentChatStore
    {
        internal Chat Chat { get; } = new()
        {
            AgentId = Guid.NewGuid(), AgentVersionId = Guid.NewGuid(),
            CreatedAtUtc = DateTime.UnixEpoch, UpdatedAtUtc = DateTime.UnixEpoch
        };
        internal bool Allowed { get; private set; } = true;
        internal int MessageCount { get; init; } = 1;
        internal int? RequestedLimit { get; private set; }
        public Task<Chat?> FindAsync(Guid owner, Guid chat, CancellationToken token) => Task.FromResult(Allowed ? Chat : null);
        public Task<IReadOnlyList<ChatMessage>?> GetMessagesAsync(Guid owner, Guid chat, long? before, int? limit, CancellationToken token)
        { Allowed = false; RequestedLimit = limit; return Task.FromResult<IReadOnlyList<ChatMessage>?>(Enumerable.Range(1, MessageCount).Select(id => new ChatMessage { Id = id, ChatId = chat, DocumentAccessTracked = true }).ToArray()); }
        public Task<IReadOnlyList<ChatMessage>?> GetExportMessagesAsync(Guid owner, Guid chat, int maxMessages, int maxBytes, CancellationToken token) =>
            GetMessagesAsync(owner, chat, null, maxMessages + 1, token);
        public Task<Chat?> CreateAsync(Guid owner, Guid agent, string title, CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<Chat>> ListAsync(Guid owner, int offset, int limit, CancellationToken token) => throw new NotSupportedException();
        public Task<Chat?> RenameAsync(Guid owner, Guid chat, string title, CancellationToken token) => throw new NotSupportedException();
        public Task<bool> DeleteAsync(Guid owner, Guid chat, CancellationToken token) => throw new NotSupportedException();
    }
}
