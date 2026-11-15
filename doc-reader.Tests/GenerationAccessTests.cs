using System.Net;
using System.Text;
using System.Text.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Options;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.AI;
using doc_reader.Infrastructure.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace doc_reader.Tests;

public sealed class GenerationAccessTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PipelineChecksBeforeAndAfterModelOnlyCalls(bool conversation)
    {
        var allowed = false;
        Task Validate(CancellationToken token) => allowed ? Task.CompletedTask : throw new ResourceAccessDeniedException();
        using var model = new SyntheticModel();
        var pipeline = new RagPipeline(BackendOptions.Read(new ConfigurationBuilder().Build(), Path.GetTempPath()), model);
        Task Generate() => conversation
            ? pipeline.AnswerInConversationAsync("question", [], false, [], validateAccess: Validate)
            : pipeline.QueryModelAsync("question", validateAccess: Validate);
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(Generate);
        Assert.Equal(0, model.GenerationCalls);
        allowed = true;
        model.OnGenerate = () => { allowed = false; return Task.CompletedTask; };
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(Generate);
        Assert.Equal(1, model.GenerationCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RevocationDuringFinalSaveClearsTheGeneratedBody(bool failSave)
    {
        var state = new ApplicationServicesTests.State();
        var access = new Access();
        var service = new ChatService(state, new ApplicationServicesTests.FakeGenerator(), new(12), PaginationOptions.Default,
            NullLogger<ChatService>.Instance, state, new ApplicationServicesTests.FakeDocuments(), access, new ImmediateInferenceExecutor(), inputLimits: TestPromptLimits.Default);
        var chat = await service.CreateAsync("safe", default);
        var intercepted = false;
        state.OnSave = () =>
        {
            if (intercepted || !state.Messages.Any(message => message.Role == ChatMessageRole.Assistant && message.Content.Length > 0)) return;
            intercepted = true;
            if (failSave) throw new InvalidOperationException("synthetic save failure");
            access.Allowed = false;
        };
        await Assert.ThrowsAnyAsync<Exception>(() => service.SendMessageAsync(chat.Id, "question", false, null, default));
        Assert.True(intercepted);
        var assistant = Assert.Single(state.Messages, message => message.Role == ChatMessageRole.Assistant);
        Assert.Equal(ChatMessageStatus.Failed, assistant.Status);
        Assert.Empty(assistant.Content);
        Assert.Empty(assistant.Sources);
        Assert.Equal(0, assistant.DocumentsSearched);
        Assert.Equal(CancellationToken.None, state.LastSaveToken);
    }

    private sealed class Access : IGenerationAccessValidator
    {
        internal bool Allowed { get; set; } = true;
        public Task ValidateAsync(Guid user, Guid session, Guid? chat, CancellationToken token) => Allowed ? Task.CompletedTask : throw new ResourceAccessDeniedException();
        public Task ValidateAgentAsync(Guid user, Guid session, Guid chat, Guid version, CancellationToken token) => ValidateAsync(user, session, null, token);
    }

    internal sealed class SyntheticModel : HttpMessageHandler
    {
        internal int GenerationCalls { get; private set; }
        internal int EmbedCalls { get; private set; }
        internal Func<Task>? OnGenerate { get; set; }
        internal Func<Task>? OnEmbed { get; set; }
        internal List<string> Prompts { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var text = await request.Content!.ReadAsStringAsync(token);
            using var body = JsonDocument.Parse(text);
            object response;
            if (request.RequestUri!.AbsolutePath == "/api/embed")
            {
                EmbedCalls++;
                if (OnEmbed is not null) await OnEmbed();
                response = new { embeddings = Enumerable.Range(0, body.RootElement.GetProperty("input").GetArrayLength()).Select(_ => new[] { 1f, 0, 0, 0 }).ToArray() };
            }
            else
            {
                GenerationCalls++;
                Prompts.Add(text);
                if (OnGenerate is not null) await OnGenerate();
                var content = body.RootElement.TryGetProperty("messages", out var messages)
                    ? EvidenceModelFixture.Respond(messages, "MODEL_PRIVATE_RESPONSE") : "MODEL_PRIVATE_RESPONSE";
                response = request.RequestUri!.AbsolutePath == "/api/generate"
                    ? (object)new { response = "MODEL_PRIVATE_RESPONSE", done = true }
                    : new { model = "synthetic", message = new { role = "assistant", content }, done = true };
            }
            return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(response), Encoding.UTF8, "application/json") };
        }
    }
}
