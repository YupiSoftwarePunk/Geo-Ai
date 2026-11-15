using doc_reader.Api.Errors;
using doc_reader.Api.Authentication;
using doc_reader.Application.DTO.Chats;
using doc_reader.Application.Options;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using doc_reader.Api.Controllers;
using doc_reader.Api.Middleware;
using doc_reader.Application.Services;
using doc_reader.Application.Contracts;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;
using State = doc_reader.Tests.ApplicationServicesTests.State;
using FakeGenerator = doc_reader.Tests.ApplicationServicesTests.FakeGenerator;
using FakeDocuments = doc_reader.Tests.ApplicationServicesTests.FakeDocuments;

namespace doc_reader.Tests;

public sealed class ChatMessageHttpTests
{
    private static readonly Guid DocumentId = Guid.Parse("10000000-0000-0000-0000-000000000001");
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EmptyReplyReturnsGenerationFailureForJsonAndStreaming(bool streaming)
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        var chat = await CreateChatAsync(client);
        app.Services.GetRequiredService<FakeGenerator>().Answer = "";
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/chats/{chat.Id}/messages")
        {
            Content = JsonContent.Create(new { prompt = "hello", useDocuments = false })
        };
        if (streaming) request.Headers.Accept.ParseAdd("application/x-ndjson");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        using var error = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("chat_generation_failed", error.RootElement.GetProperty("code").GetString());
        Assert.Equal(doc_reader.Domain.Entities.ChatMessageStatus.Failed, app.Services.GetRequiredService<State>().Messages.Last().Status);
    }

    [Fact]
    public async Task StreamingReplyArrivesBeforeGenerationCompletes()
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        var chat = await CreateChatAsync(client);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var generator = app.Services.GetRequiredService<FakeGenerator>();
        generator.OnStream = async (onDelta, token) =>
        {
            await onDelta("an", token);
            await finish.Task.WaitAsync(token);
            await onDelta("swer", token);
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/chats/{chat.Id}/messages")
        {
            Content = JsonContent.Create(new { prompt = "hello", useDocuments = true })
        };
        request.Headers.Accept.ParseAdd("application/x-ndjson");
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("application/x-ndjson", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal("no", response.Headers.GetValues("X-Accel-Buffering").Single());
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
            using var first = JsonDocument.Parse((await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)))!);
            Assert.Equal("delta", first.RootElement.GetProperty("type").GetString());
            Assert.Equal("an", first.RootElement.GetProperty("content").GetString());
            var state = app.Services.GetRequiredService<State>();
            Assert.Equal(doc_reader.Domain.Entities.ChatMessageStatus.Pending, state.Messages[1].Status);
            finish.SetResult();
            using var second = JsonDocument.Parse((await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)))!);
            Assert.Equal("swer", second.RootElement.GetProperty("content").GetString());
            using var last = JsonDocument.Parse((await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)))!);
            Assert.Equal("completed", last.RootElement.GetProperty("type").GetString());
            var message = last.RootElement.GetProperty("message");
            Assert.Equal("answer", message.GetProperty("content").GetString());
            Assert.Equal(JsonValueKind.String, message.GetProperty("id").ValueKind);
            Assert.Equal("test.txt", message.GetProperty("sources")[0].GetString());
            var link = Assert.Single(message.GetProperty("documentLinks").EnumerateArray());
            Assert.Equal(DocumentId, link.GetProperty("documentId").GetGuid());
            Assert.Equal("test.txt", link.GetProperty("fileName").GetString());
            Assert.Equal($"/api/documents/{DocumentId}/download", link.GetProperty("downloadUrl").GetString());
            Assert.Equal(1, message.GetProperty("documentsSearched").GetInt32());
            Assert.Equal("answer", state.Messages[1].Content);
            Assert.Equal(doc_reader.Domain.Entities.ChatMessageStatus.Completed, state.Messages[1].Status);
            Assert.Equal(2, state.Messages.Count);
            Assert.Null(await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally { finish.TrySetResult(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StreamingFailurePreservesPartialReplyAndReportsRequestId(bool useDocuments)
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        var chat = await CreateChatAsync(client);
        app.Services.GetRequiredService<FakeGenerator>().OnStream = async (onDelta, token) =>
        {
            await onDelta("часть ответа", token);
            throw new InvalidOperationException("private model failure");
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/chats/{chat.Id}/messages")
        {
            Content = JsonContent.Create(new { prompt = "hello", useDocuments })
        };
        request.Headers.Accept.ParseAdd("application/x-ndjson");
        request.Headers.Add("X-Request-ID", "stream-failure-test");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        var lines = body.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        using var error = JsonDocument.Parse(lines[1]);
        Assert.Equal("error", error.RootElement.GetProperty("type").GetString());
        Assert.Equal("chat_generation_failed", error.RootElement.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("stream-failure-test", error.RootElement.GetProperty("error").GetProperty("requestId").GetString());
        Assert.DoesNotContain("private model failure", body);
        var stored = app.Services.GetRequiredService<State>().Messages[1];
        Assert.Equal("часть ответа", stored.Content);
        Assert.Equal(doc_reader.Domain.Entities.ChatMessageStatus.Failed, stored.Status);
        Assert.Equal(useDocuments ? new[] { DocumentId } : [], stored.DocumentReferences.Select(reference => reference.DocumentId).ToArray());
    }

    [Fact]
    public async Task StreamingCancellationPreservesPartialReply()
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        var chat = await CreateChatAsync(client);
        using var cancellation = new CancellationTokenSource();
        app.Services.GetRequiredService<FakeGenerator>().OnStream = async (onDelta, token) =>
        {
            await onDelta("partial", token);
            cancellation.Cancel();
            token.ThrowIfCancellationRequested();
        };
        await using var scope = app.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<ChatService>();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.SendMessageAsync(chat.Id, "hello", false, 2048,
            cancellation.Token, (_, _) => Task.CompletedTask));
        var stored = app.Services.GetRequiredService<State>().Messages[1];
        Assert.Equal("partial", stored.Content);
        Assert.Equal(doc_reader.Domain.Entities.ChatMessageStatus.Failed, stored.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StreamingRevocationBlocksFurtherDeltasAndDiscardsStoredPartial(bool afterFirstDelta)
    {
        var access = new RevocableAccess();
        await using var app = await StartAsync(access);
        using var client = app.GetTestClient();
        var chat = await CreateChatAsync(client);
        app.Services.GetRequiredService<FakeGenerator>().OnStream = async (onDelta, token) =>
        {
            if (afterFirstDelta) await onDelta("allowed prefix", token);
            access.Allowed = false;
            await onDelta("revoked private content", token);
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/chats/{chat.Id}/messages")
        {
            Content = JsonContent.Create(new { prompt = "hello", useDocuments = false })
        };
        request.Headers.Accept.ParseAdd("application/x-ndjson");
        request.Headers.Add("X-Request-ID", "stream-revocation");
        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("revoked private content", body);
        if (afterFirstDelta)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("application/x-ndjson", response.Content.Headers.ContentType?.MediaType);
            var lines = body.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(2, lines.Length);
            using var delta = JsonDocument.Parse(lines[0]);
            Assert.Equal("allowed prefix", delta.RootElement.GetProperty("content").GetString());
            using var error = JsonDocument.Parse(lines[1]);
            Assert.Equal("error", error.RootElement.GetProperty("type").GetString());
            Assert.Equal("access_denied", error.RootElement.GetProperty("error").GetProperty("code").GetString());
            Assert.Equal("stream-revocation", error.RootElement.GetProperty("error").GetProperty("requestId").GetString());
        }
        else
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            using var error = JsonDocument.Parse(body);
            Assert.Equal("access_denied", error.RootElement.GetProperty("code").GetString());
        }
        var stored = app.Services.GetRequiredService<State>().Messages[1];
        Assert.Empty(stored.Content);
        Assert.Empty(stored.Sources);
        Assert.Equal(doc_reader.Domain.Entities.ChatMessageStatus.Failed, stored.Status);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(1024)]
    [InlineData(2048)]
    [InlineData(4096)]
    public async Task ValidRequestReachesGeneratorAndPersistsAnswer(int? contextTokens)
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Request-ID", "dto-test");
        var chat = await CreateChatAsync(client);
        using var response = await client.PostAsJsonAsync($"/api/chats/{chat.Id}/messages", new { prompt = "hello", useDocuments = false, contextTokens });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var message = await response.Content.ReadFromJsonAsync<ChatMessageResponse>();
        Assert.Equal("completed", message!.Status);
        Assert.Equal("answer", message.Content);
        Assert.False(message.UsedDocuments);
        Assert.Equal("dto-test", response.Headers.GetValues("X-Request-ID").Single());
        var generator = app.Services.GetRequiredService<FakeGenerator>();
        Assert.Equal(1, generator.Calls);
        Assert.Equal(contextTokens, generator.ContextTokens);
        Assert.Equal(2, app.Services.GetRequiredService<State>().Messages.Count);
    }

    [Fact]
    public async Task OmittedOptionsKeepDocumentModeAndDefaultContext()
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        var chat = await CreateChatAsync(client);
        using var response = await client.PostAsJsonAsync($"/api/chats/{chat.Id}/messages", new { prompt = "hello" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var message = await response.Content.ReadFromJsonAsync<ChatMessageResponse>();
        Assert.True(message!.UsedDocuments);
        Assert.Equal(new[] { "test.txt" }, message.Sources);
        Assert.Null(app.Services.GetRequiredService<FakeGenerator>().ContextTokens);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1023)]
    [InlineData(4097)]
    [InlineData(int.MaxValue)]
    public async Task OutOfRangeContextIsValidationErrorWithoutMessages(int contextTokens)
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        var chat = await CreateChatAsync(client);
        using var response = await client.PostAsJsonAsync($"/api/chats/{chat.Id}/messages", new { prompt = "hello", useDocuments = false, contextTokens });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Contains(body.RootElement.GetProperty("errors").EnumerateObject(), property => property.Name == "contextTokens");
        Assert.Equal(0, app.Services.GetRequiredService<FakeGenerator>().Calls);
        Assert.Empty(app.Services.GetRequiredService<State>().Messages);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"prompt\":null}")]
    [InlineData("{\"prompt\":\"   \"}")]
    [InlineData("{\"prompt\":\"hello\",\"contextTokens\":\"invalid\"}")]
    [InlineData("{\"prompt\":\"hello\",\"contextTokens\":1.5}")]
    [InlineData("{\"prompt\":\"hello\",\"useDocuments\":\"invalid\"}")]
    public async Task InvalidInputDoesNotWriteHistory(string json)
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        var chat = await CreateChatAsync(client);
        using var response = await client.PostAsync($"/api/chats/{chat.Id}/messages", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, app.Services.GetRequiredService<FakeGenerator>().Calls);
        Assert.Empty(app.Services.GetRequiredService<State>().Messages);
    }

    private static async Task<ChatSummaryResponse> CreateChatAsync(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync("/api/chats", new { title = "DTO test" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ChatSummaryResponse>())!;
    }

    internal static async Task<WebApplication> StartAsync(IGenerationAccessValidator? access = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddControllers().AddApplicationPart(typeof(ChatsController).Assembly).AddApiErrors();
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, TestAuthentication>("test", _ => { });
        builder.Services.AddBackendAuthorization();
        builder.Services.AddSingleton<State>();
        builder.Services.AddSingleton<IChatStore>(provider => provider.GetRequiredService<State>());
        builder.Services.AddSingleton<ICurrentUser>(provider => provider.GetRequiredService<State>());
        builder.Services.AddSingleton<IGenerationAccessValidator>(access ?? new AllowGenerationAccess());
        builder.Services.AddSingleton<IInferenceExecutor, ImmediateInferenceExecutor>();
        builder.Services.AddSingleton<FakeGenerator>();
        builder.Services.AddSingleton<IAnswerGenerator>(provider => provider.GetRequiredService<FakeGenerator>());
        builder.Services.AddSingleton<IDocumentLibrary>(new FakeDocuments { Documents = [new("test.txt", "test document", DocumentId)] });
        builder.Services.AddSingleton(new ChatHistoryOptions(12));
        builder.Services.AddSingleton(new PromptInputLimits(4096, 512, 256));
        builder.Services.AddSingleton(PaginationOptions.Default);
        builder.Services.AddScoped<ChatService>();
        builder.Services.AddScoped<QueryService>();
        var app = builder.Build();
        app.UseMiddleware<RequestDiagnosticsMiddleware>();
        app.UseMiddleware<ApiExceptionMiddleware>();
        app.UseStatusCodePages(context => ApiErrors.WriteAsync(context.HttpContext, ApiErrors.ForStatus(context.HttpContext.Response.StatusCode)));
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();
        return app;
    }

    private sealed class RevocableAccess : IGenerationAccessValidator
    {
        internal bool Allowed { get; set; } = true;
        public Task ValidateAsync(Guid userId, Guid sessionId, Guid? chatId, CancellationToken token) =>
            Allowed ? Task.CompletedTask : throw new doc_reader.Application.Exceptions.ResourceAccessDeniedException();
        public Task ValidateAgentAsync(Guid userId, Guid sessionId, Guid chatId, Guid versionId, CancellationToken token) =>
            ValidateAsync(userId, sessionId, chatId, token);
    }

    private sealed class TestAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(
            AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([
                new Claim(ClaimTypes.Name, "test"), new Claim(ClaimTypes.Role, "user")], "test")), "test")));
    }
}
