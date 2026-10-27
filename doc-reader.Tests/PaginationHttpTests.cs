using System.Globalization;
using System.Net;
using System.Text.Json;
using doc_reader.Application.DTO.Errors;
using doc_reader.Application.Options;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Configuration;
using Microsoft.Extensions.Configuration;
using Xunit;
using Host = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

public sealed class PaginationHttpTests
{
    [Fact]
    public async Task MessageCursorPagesHaveNoGapsOrDuplicatesAndKeepChronologicalOrder()
    {
        await using var host = await Host.StartAsync(new PaginationOptions(2, 3));
        await host.LoginAsync();
        var chat = await host.CreateChatAsync();
        foreach (var id in Enumerable.Range(1, 5)) Seed(host, chat.Id, id);
        var collected = new List<string>();
        string? cursor = null;
        foreach (var expected in new[] { new[] { "4", "5" }, new[] { "2", "3" }, new[] { "1" } })
        {
            var path = $"/api/chats/{chat.Id}/messages" + (cursor is null ? "" : $"?beforeMessageId={cursor}");
            using var response = await host.SendAsync(HttpMethod.Get, path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("2", response.Headers.GetValues("X-Page-Limit").Single());
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var ids = json.RootElement.EnumerateArray().Select(item => item.GetProperty("id").GetString()!).ToArray();
            Assert.Equal(expected, ids);
            collected.AddRange(ids);
            if (expected[0] != "1")
            {
                Assert.Equal("true", response.Headers.GetValues("X-Has-More").Single());
                cursor = response.Headers.GetValues("X-Next-Cursor").Single();
                Assert.Equal(expected[0], cursor);
            }
            else
            {
                Assert.Equal("false", response.Headers.GetValues("X-Has-More").Single());
                Assert.False(response.Headers.Contains("X-Next-Cursor"));
            }
        }
        Assert.Equal(5, collected.Distinct().Count());
        using var empty = await host.SendAsync(HttpMethod.Get, $"/api/chats/{chat.Id}/messages?beforeMessageId=1");
        Assert.Equal("[]", await empty.Content.ReadAsStringAsync());
        Assert.Equal("false", empty.Headers.GetValues("X-Has-More").Single());
    }

    [Fact]
    public async Task FullInt64IdsRemainExactInJsonAndCursorIncludingAdminHistory()
    {
        await using var host = await Host.StartAsync(new PaginationOptions(1, 2));
        await host.LoginAsync();
        var chat = await host.CreateChatAsync();
        Seed(host, chat.Id, 9007199254740993);
        Seed(host, chat.Id, long.MaxValue);
        foreach (var path in new[] { $"/api/chats/{chat.Id}/messages", $"/api/users/{host.State.UserId}/chats/{chat.Id}/messages" })
        {
            using var latest = await host.SendAsync(HttpMethod.Get, path);
            using var json = JsonDocument.Parse(await latest.Content.ReadAsStringAsync());
            Assert.Equal("9223372036854775807", json.RootElement[0].GetProperty("id").GetString());
            var cursor = latest.Headers.GetValues("X-Next-Cursor").Single();
            Assert.Equal("9223372036854775807", cursor);
            using var previous = await host.SendAsync(HttpMethod.Get, path + $"?beforeMessageId={cursor}");
            using var older = JsonDocument.Parse(await previous.Content.ReadAsStringAsync());
            Assert.Equal("9007199254740993", older.RootElement[0].GetProperty("id").GetString());
            Assert.Equal("false", previous.Headers.GetValues("X-Has-More").Single());
        }
    }

    [Theory]
    [InlineData("limit=0", "limit")]
    [InlineData("limit=-1", "limit")]
    [InlineData("limit=4", "limit")]
    [InlineData("limit=", "limit")]
    [InlineData("limit=1&limit=2", "limit")]
    [InlineData("beforeMessageId=0", "beforeMessageId")]
    [InlineData("beforeMessageId=-1", "beforeMessageId")]
    [InlineData("beforeMessageId=01", "beforeMessageId")]
    [InlineData("beforeMessageId=1%00", "beforeMessageId")]
    [InlineData("beforeMessageId=%D9%A1", "beforeMessageId")]
    [InlineData("beforeMessageId=", "beforeMessageId")]
    [InlineData("beforeMessageId=1&beforeMessageId=2", "beforeMessageId")]
    [InlineData("beforeMessageId=9223372036854775808", "beforeMessageId")]
    [InlineData("beforeMessageId=SYNTHETIC_SECRET", "beforeMessageId")]
    public async Task InvalidMessagePaginationUsesUnified400(string query, string field)
    {
        await using var host = await Host.StartAsync(new PaginationOptions(2, 3));
        await host.LoginAsync();
        var chat = await host.CreateChatAsync();
        using var response = await host.SendAsync(HttpMethod.Get, $"/api/chats/{chat.Id}/messages?{query}");
        await AssertValidationAsync(response, field);
        Assert.Empty(host.State.Messages);
    }

    [Theory]
    [InlineData("/api/chats")]
    [InlineData("/api/users")]
    [InlineData("admin-chats")]
    public async Task CollectionPagesHaveDeterministicTiesAndOffsetHeaders(string path)
    {
        await using var host = await Host.StartAsync(new PaginationOptions(2, 3));
        await host.LoginAsync();
        var timestamp = new DateTime(2026, 10, 26, 0, 0, 0, DateTimeKind.Utc);
        for (var i = 1; i <= 5; i++)
        {
            var id = Guid.Parse($"00000000-0000-0000-0000-{i:D12}");
            host.State.Chats.Add(new Chat { Id = id, UserId = host.State.UserId, Title = $"chat-{i}", CreatedAtUtc = timestamp, UpdatedAtUtc = timestamp });
            if (path == "/api/users") host.State.Users.Add(new AppUser { Id = id, Username = $"user-{i}", NormalizedUsername = $"USER-{i}", CreatedAtUtc = timestamp });
        }
        if (path == "admin-chats") path = $"/api/users/{host.State.UserId}/chats";
        using var first = await host.SendAsync(HttpMethod.Get, path);
        Assert.Equal("2", first.Headers.GetValues("X-Next-Offset").Single());
        Assert.Equal("true", first.Headers.GetValues("X-Has-More").Single());
        using var firstBody = JsonDocument.Parse(await first.Content.ReadAsStringAsync());
        Assert.Equal(2, firstBody.RootElement.GetArrayLength());
        using var second = await host.SendAsync(HttpMethod.Get, path + "?offset=2&limit=2");
        using var secondBody = JsonDocument.Parse(await second.Content.ReadAsStringAsync());
        Assert.NotEqual(firstBody.RootElement[1].GetProperty("id").GetString(), secondBody.RootElement[0].GetProperty("id").GetString());
        using var empty = await host.SendAsync(HttpMethod.Get, path + "?offset=100");
        Assert.Equal("[]", await empty.Content.ReadAsStringAsync());
        Assert.Equal("false", empty.Headers.GetValues("X-Has-More").Single());
        Assert.False(empty.Headers.Contains("X-Next-Offset"));
    }

    [Theory]
    [InlineData("offset=-1", "offset")]
    [InlineData("offset=2147483647", "offset")]
    [InlineData("offset=0&offset=1", "offset")]
    [InlineData("limit=4", "limit")]
    public async Task CollectionPaginationRejectsInvalidParameters(string query, string field)
    {
        await using var host = await Host.StartAsync(new PaginationOptions(2, 3));
        await host.LoginAsync();
        using var response = await host.SendAsync(HttpMethod.Get, "/api/users?" + query);
        await AssertValidationAsync(response, field);
    }

    [Theory]
    [InlineData("/api/chats/not-a-guid", "chatId")]
    [InlineData("/api/chats/00000000-0000-0000-0000-000000000000", "chatId")]
    [InlineData("/api/users/00000000-0000-0000-0000-000000000000/chats", "userId")]
    public async Task InvalidAndEmptyUuidsAreValidationErrors(string path, string field)
    {
        await using var host = await Host.StartAsync();
        await host.LoginAsync();
        using var response = await host.SendAsync(HttpMethod.Get, path);
        await AssertValidationAsync(response, field);
    }

    [Fact]
    public async Task LongTitleIsRejectedRatherThanSilentlyTruncated()
    {
        await using var host = await Host.StartAsync();
        await host.LoginAsync();
        using var response = await host.SendAsync(HttpMethod.Post, "/api/chats", JsonSerializer.Serialize(new { title = new string('x', 201) }));
        await AssertValidationAsync(response, "title");
        Assert.Empty(host.State.Chats);
    }

    [Theory]
    [InlineData("API_DEFAULT_PAGE_SIZE", "0")]
    [InlineData("API_MAX_PAGE_SIZE", "0")]
    [InlineData("API_MAX_PAGE_SIZE", "2147483647")]
    [InlineData("API_MAX_PAGE_SIZE", "SYNTHETIC_SECRET")]
    public void InvalidPaginationConfigurationHasSafeDiagnostics(string key, string value)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [key] = value }).Build();
        var error = Assert.Throws<ApplicationConfigurationException>(() => BackendOptions.Read(configuration, Path.GetTempPath()));
        Assert.Contains(key, error.Message);
        Assert.DoesNotContain("SYNTHETIC_SECRET", error.ToString());
    }

    [Fact]
    public void DefaultCannotExceedMaximumAndExistingDefaultsArePreserved()
    {
        var empty = new ConfigurationBuilder().Build();
        Assert.Equal(new PaginationOptions(50, 100), BackendOptions.Read(empty, Path.GetTempPath()).Pagination);
        var invalid = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["API_DEFAULT_PAGE_SIZE"] = "4", ["API_MAX_PAGE_SIZE"] = "3" }).Build();
        Assert.Throws<ApplicationConfigurationException>(() => BackendOptions.Read(invalid, Path.GetTempPath()));
    }

    [Fact]
    public async Task OnlyFlatPaginationParametersParticipateInBinding()
    {
        await using var host = await Host.StartAsync(new PaginationOptions(2, 3));
        await host.LoginAsync();
        var chat = await host.CreateChatAsync();
        Seed(host, chat.Id, 1);
        using var response = await host.SendAsync(HttpMethod.Get,
            $"/api/chats/{chat.Id}/messages?limit=2&page.limit=9999&page.beforeMessageId=0");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("2", response.Headers.GetValues("X-Page-Limit").Single());
    }
    private static void Seed(Host host, Guid chatId, long id) => host.State.Messages.Add(new ChatMessage
    {
        Id = id,
        ChatId = chatId,
        Role = ChatMessageRole.User,
        Content = id.ToString(CultureInfo.InvariantCulture),
        Status = ChatMessageStatus.Completed,
        CreatedAtUtc = DateTime.UtcNow
    });

    private static async Task AssertValidationAsync(HttpResponseMessage response, string field)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("SYNTHETIC_SECRET", body);
        var error = JsonSerializer.Deserialize<ApiErrorResponse>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal("validation_failed", error.Code);
        Assert.Contains(field, error.Errors!.Keys);
        Assert.Equal(response.Headers.GetValues("X-Request-ID").Single(), error.RequestId);
    }
}
