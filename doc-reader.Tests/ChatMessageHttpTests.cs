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

    internal static async Task<WebApplication> StartAsync()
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
        builder.Services.AddSingleton<IGenerationAccessValidator, AllowGenerationAccess>();
        builder.Services.AddSingleton<FakeGenerator>();
        builder.Services.AddSingleton<IAnswerGenerator>(provider => provider.GetRequiredService<FakeGenerator>());
        builder.Services.AddSingleton<IDocumentLibrary>(new FakeDocuments { Documents = [new("test.txt", "test document")] });
        builder.Services.AddSingleton(new ChatHistoryOptions(12));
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

    private sealed class TestAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(
            AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([
                new Claim(ClaimTypes.Name, "test"), new Claim(ClaimTypes.Role, "user")], "test")), "test")));
    }
}
