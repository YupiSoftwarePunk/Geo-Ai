using System.Net;
using System.Net.Http.Json;
using doc_reader.Api.Fixtures;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Chats;
using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.Options;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using TestHost = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

public sealed class AgentChatReadTests
{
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
        var service = new AgentChatService(store, new ApplicationServicesTests.State(), new ApplicationServicesTests.FakeDocuments(), PaginationOptions.Default, new EmptyAgentDocuments(), new AllowGenerationAccess());
        if (export) Assert.Null(await service.ExportAsync(store.Chat.Id, default));
        else Assert.Null(await service.GetMessagesAsync(store.Chat.Id, new MessagePageRequest(), default));
        Assert.False(store.Allowed);
    }

    private sealed class RevokingStore : IAgentChatStore
    {
        internal Chat Chat { get; } = new() { AgentId = Guid.NewGuid(), AgentVersionId = Guid.NewGuid() };
        internal bool Allowed { get; private set; } = true;
        public Task<Chat?> FindAsync(Guid owner, Guid chat, CancellationToken token) => Task.FromResult(Allowed ? Chat : null);
        public Task<IReadOnlyList<ChatMessage>?> GetMessagesAsync(Guid owner, Guid chat, long? before, int? limit, CancellationToken token)
        { Allowed = false; return Task.FromResult<IReadOnlyList<ChatMessage>?>([new() { Id = 1, ChatId = chat, DocumentAccessTracked = true }]); }
        public Task<Chat?> CreateAsync(Guid owner, Guid agent, string title, CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<Chat>> ListAsync(Guid owner, int offset, int limit, CancellationToken token) => throw new NotSupportedException();
        public Task<Chat?> RenameAsync(Guid owner, Guid chat, string title, CancellationToken token) => throw new NotSupportedException();
        public Task<bool> DeleteAsync(Guid owner, Guid chat, CancellationToken token) => throw new NotSupportedException();
    }
}
