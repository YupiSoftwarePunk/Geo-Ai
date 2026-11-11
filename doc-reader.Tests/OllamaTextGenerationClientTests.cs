using System.Net;
using System.Text;
using System.Text.Json;
using doc_reader.Application.Models;
using doc_reader.Infrastructure.AI;
using doc_reader.Infrastructure.Configuration;
using OllamaSharp;
using Xunit;

namespace doc_reader.Tests;

public sealed class OllamaTextGenerationClientTests
{
    private static readonly ModelOptions Runtime = new("unused-default", "embedding", 4096, "0", 0, Timeout.InfiniteTimeSpan);

    [Fact]
    public async Task ChatRequestsJsonOnlyWhenExplicitlyRequested()
    {
        using var handler = new ModelHandler(true);
        using var http = new HttpClient(handler) { BaseAddress = new("http://localhost:11434") };
        var client = new OllamaTextGenerationClient(new OllamaApiClient(http), Runtime);
        await client.ChatAsync([new("user", "question")], new("model", 1024, JsonOutput: true), default);
        using var body = JsonDocument.Parse(handler.Body!);
        Assert.Equal("json", body.RootElement.GetProperty("format").GetString());
    }

    [Fact]
    public async Task ChatPassesStructuredJsonSchema()
    {
        using var handler = new ModelHandler(true);
        using var http = new HttpClient(handler) { BaseAddress = new("http://localhost:11434") };
        var client = new OllamaTextGenerationClient(new OllamaApiClient(http), Runtime);
        await client.ChatAsync([new("user", "question")], new("model", 1024, JsonOutput: true, JsonSchema: ValidatedEvidenceAnswer.CitationSchema), default);
        using var body = JsonDocument.Parse(handler.Body!);
        var required = body.RootElement.GetProperty("format").GetProperty("required").EnumerateArray().Select(value => value.GetString()).ToArray();
        Assert.Contains("citations", required);
        Assert.Contains("conflict", required);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task PreservesParametersAndRussianText(bool chat)
    {
        using var handler = new ModelHandler(chat);
        using var http = new HttpClient(handler) { BaseAddress = new("http://localhost:11434") };
        var client = new OllamaTextGenerationClient(new OllamaApiClient(http), Runtime);
        var options = new TextGenerationOptions("local-model-alias", 2048, 0.25, 64);
        var answer = chat ? await client.ChatAsync([new("system", "Правила"), new("user", "Привет")], options, default) :
            await client.GenerateAsync("Привет", options, default);
        Assert.Equal("Здравствуйте", answer);
        using var body = JsonDocument.Parse(handler.Body!);
        var root = body.RootElement;
        Assert.Equal("local-model-alias", root.GetProperty("model").GetString()); Assert.False(root.GetProperty("stream").GetBoolean());
        var settings = root.GetProperty("options"); Assert.Equal(2048, settings.GetProperty("num_ctx").GetInt32());
        Assert.Equal(0, settings.GetProperty("num_gpu").GetInt32()); Assert.Equal(0.25, settings.GetProperty("temperature").GetDouble()); Assert.Equal(64, settings.GetProperty("num_predict").GetInt32());
        Assert.Equal(chat ? "/api/chat" : "/api/generate", handler.Path);
        if (chat) { Assert.Equal("Правила", root.GetProperty("messages")[0].GetProperty("content").GetString()); Assert.Equal("Привет", root.GetProperty("messages")[1].GetProperty("content").GetString()); }
        else Assert.Equal("Привет", root.GetProperty("prompt").GetString());
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task CancelsInFlightRequestAndAllowsNextCall(bool chat)
    {
        using var handler = new ModelHandler(chat) { BlockFirst = true };
        using var http = new HttpClient(handler) { BaseAddress = new("http://localhost:11434") };
        var client = new OllamaTextGenerationClient(new OllamaApiClient(http), Runtime);
        using var cancellation = new CancellationTokenSource();
        Task<string> Send(CancellationToken token) => chat ? client.ChatAsync([new("user", "Привет")], new("model", 1024), token) : client.GenerateAsync("Привет", new("model", 1024), token);
        var pending = Send(cancellation.Token); await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(10)); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal("Здравствуйте", await Send(default)); Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task RejectsUnexpectedToolsInsteadOfExecutingThem()
    {
        using var handler = new ModelHandler(true) { Tools = true };
        using var http = new HttpClient(handler) { BaseAddress = new("http://localhost:11434") };
        var client = new OllamaTextGenerationClient(new OllamaApiClient(http), Runtime);
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.ChatAsync([new("user", "Привет")], new("model", 1024), default));
        Assert.Equal(1, handler.Calls);
    }

    private sealed class ModelHandler(bool chat) : HttpMessageHandler
    {
        internal bool BlockFirst { get; init; }
        internal bool Tools { get; init; }
        internal int Calls { get; private set; }
        internal string? Body { get; private set; }
        internal string? Path { get; private set; }
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++; Body = await request.Content!.ReadAsStringAsync(token); Path = request.RequestUri!.AbsolutePath;
            Started.TrySetResult(); if (BlockFirst && Calls == 1) await Task.Delay(Timeout.InfiniteTimeSpan, token);
            var payload = Tools ? """{"message":{"role":"assistant","content":"","tool_calls":[{"function":{"name":"unavailable","arguments":{}}}]},"done":true}""" :
                chat ? JsonSerializer.Serialize(new { message = new { role = "assistant", content = "Здравствуйте" }, done = true }) :
                    JsonSerializer.Serialize(new { response = "Здравствуйте", done = true });
            return new(HttpStatusCode.OK) { Content = new StringContent(payload, Encoding.UTF8, "application/json") };
        }
    }
}
