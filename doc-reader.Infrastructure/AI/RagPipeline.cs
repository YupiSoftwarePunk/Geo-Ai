using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Linq;
using System.Threading.Tasks;
using doc_reader.Application.Models;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using OllamaSharp;
using Qdrant.Client;
using Qdrant.Client.Grpc;

namespace doc_reader.Infrastructure.AI;

public class RagPipeline : IAnswerGenerator, IAgentAnswerGenerator
{
    private readonly OllamaApiClient _ollama;
    private readonly QdrantClient _qdrant;
    private readonly int _contextLength;
    private readonly string _keepAlive;
    private readonly SemaphoreSlim _indexGate = new(1, 1);
    private string? _indexedCorpusHash;
    private readonly doc_reader.Infrastructure.Configuration.BackendOptions _options;
    private readonly IDocumentScopeValidator? _scopeValidator;

    public RagPipeline(doc_reader.Infrastructure.Configuration.BackendOptions options) : this(options, new OllamaErrorHandler()) { }

    public RagPipeline(doc_reader.Infrastructure.Configuration.BackendOptions options, IDocumentScopeValidator scopeValidator)
        : this(options, new OllamaErrorHandler(), scopeValidator) { }

    internal RagPipeline(doc_reader.Infrastructure.Configuration.BackendOptions options, HttpMessageHandler modelHandler, IDocumentScopeValidator? scopeValidator = null)
    {
        _options = options;
        _scopeValidator = scopeValidator;
        _contextLength = options.Model.ContextLength;
        _keepAlive = options.Model.KeepAlive;
        var ollamaHttpClient = new HttpClient(modelHandler)
        {
            BaseAddress = options.Endpoints.Ollama,
            Timeout = options.Model.RequestTimeout
        };
        _ollama = new OllamaApiClient(ollamaHttpClient);
        _qdrant = new QdrantClient(options.Endpoints.QdrantHost, options.Endpoints.QdrantGrpcPort);
    }

    private async Task EnsureCollectionAsync(CancellationToken cancellationToken = default)
    {
        if (await _qdrant.CollectionExistsAsync(_options.Vector.Collection, cancellationToken)) return;
        try
        {
            await _qdrant.CreateCollectionAsync(
            _options.Vector.Collection,
            new VectorParams { Size = (ulong)_options.Vector.Dimensions, Distance = Distance.Cosine },
            cancellationToken: cancellationToken);
        }
        catch (Grpc.Core.RpcException exception) when (exception.StatusCode == Grpc.Core.StatusCode.AlreadyExists) { }
    }

    public async Task<string> QueryDocumentsAsync(
        string userQuestion,
        IReadOnlyList<SourceDocument> documents,
        CancellationToken cancellationToken = default, Func<CancellationToken, Task>? validateAccess = null)
    {
        await _indexGate.WaitAsync(cancellationToken);
        try
        {
            await ValidateRequestAsync(documents, validateAccess, cancellationToken);
            var corpusHash = ComputeCorpusHash(documents);
            if (!string.Equals(corpusHash, _indexedCorpusHash, StringComparison.Ordinal))
            {
                await EnsureCollectionAsync(cancellationToken);
                await IngestDocumentsAsync(documents, cancellationToken, validateAccess);
                _indexedCorpusHash = corpusHash;
            }

            await ValidateRequestAsync(documents, validateAccess, cancellationToken);
            return await QueryIndexedAsync(userQuestion, documents, cancellationToken, validateAccess);
        }
        finally
        {
            _indexGate.Release();
        }
    }

    public async Task<string> QueryModelAsync(string userPrompt, CancellationToken cancellationToken = default, Func<CancellationToken, Task>? validateAccess = null)
    {
        var prompt = $"""
            Answer the user's request directly using your general knowledge. Do not use or refer to the documents folder.

            User request:
            {userPrompt}
            """;
        await ValidateRequestAsync([], validateAccess, cancellationToken);
        var answer = await GenerateAnswerAsync(prompt, cancellationToken);
        await ValidateRequestAsync([], validateAccess, cancellationToken);
        return answer;
    }

    public Task<ChatAnswer> AnswerInConversationAsync(string userQuestion, IReadOnlyList<ConversationTurn> history, bool useDocuments,
        IReadOnlyList<SourceDocument> documents, int? contextTokens = null, CancellationToken cancellationToken = default, Func<CancellationToken, Task>? validateAccess = null) =>
        AnswerConversationCoreAsync(userQuestion, history, useDocuments, documents, contextTokens, cancellationToken, validateAccess, null);

    public Task<ChatAnswer> AnswerForAgentAsync(AgentGenerationSettings settings, string prompt, IReadOnlyList<ConversationTurn> history,
        bool useDocuments, IReadOnlyList<SourceDocument> documents, Func<CancellationToken, Task> validateAccess, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(settings.Model) || settings.Temperature is double temperature && (!double.IsFinite(temperature) || temperature < 0 || temperature > float.MaxValue))
            throw new InvalidOperationException("Unsupported agent model settings.");
        return AnswerConversationCoreAsync(prompt, history, useDocuments, documents, settings.ContextTokens, token, validateAccess, settings);
    }

    private async Task<ChatAnswer> AnswerConversationCoreAsync(string userQuestion, IReadOnlyList<ConversationTurn> history, bool useDocuments,
        IReadOnlyList<SourceDocument> documents, int? contextTokens, CancellationToken cancellationToken, Func<CancellationToken, Task>? validateAccess, AgentGenerationSettings? settings)
    {
        if (!useDocuments)
        {
            await ValidateRequestAsync([], validateAccess, cancellationToken);
            var answerWithoutDocuments = await GenerateConversationAnswerAsync(
                userQuestion,
                history,
                SystemPrompt("Answer the user's request directly using your general knowledge. Do not use or refer to any documents.", settings),
                contextTokens,
                cancellationToken, settings);
            await ValidateRequestAsync([], validateAccess, cancellationToken);
            return new ChatAnswer(answerWithoutDocuments, false, 0, Array.Empty<string>());
        }

        if (documents.Count == 0)
        {
            throw new InvalidOperationException("The documents folder contains no readable text.");
        }

        await _indexGate.WaitAsync(cancellationToken);
        try
        {
            await ValidateRequestAsync(documents, validateAccess, cancellationToken);
            var corpusHash = ComputeCorpusHash(documents);
            if (!string.Equals(corpusHash, _indexedCorpusHash, StringComparison.Ordinal))
            {
                await EnsureCollectionAsync(cancellationToken);
                await IngestDocumentsAsync(documents, cancellationToken, validateAccess);
                _indexedCorpusHash = corpusHash;
            }

            var retrievalQuery = string.Join("\n", history.TakeLast(6)
                .Select(turn => $"{turn.Role}: {turn.Content}")
                .Append($"user: {userQuestion}"));
            await ValidateRequestAsync(documents, validateAccess, cancellationToken);
            var queryEmbedding = await _ollama.EmbedAsync(new OllamaSharp.Models.EmbedRequest
            {
                Model = _options.Model.EmbeddingModel,
                Input = new List<string> { retrievalQuery },
                Options = new OllamaSharp.Models.RequestOptions { NumGpu = _options.Model.GpuLayers }
            }, cancellationToken);

            await ValidateRequestAsync(documents, validateAccess, cancellationToken);
            var searchResult = await _qdrant.QueryAsync(
                _options.Vector.Collection,
                queryEmbedding.Embeddings[0].ToArray(),
                filter: ScopeFilter(documents),
                limit: (ulong)_options.Rag.SearchLimit,
                payloadSelector: true,
                cancellationToken: cancellationToken);

            var allowedSources = documents.GroupBy(IndexKey).ToDictionary(group => group.Key, group => group.First().Source, StringComparer.Ordinal);
            var retrieved = searchResult.Where(point => point.Payload.TryGetValue("document_key", out var key) && allowedSources.ContainsKey(key.StringValue)).Select(point =>
            {
                var source = allowedSources[point.Payload["document_key"].StringValue];
                var text = point.Payload.TryGetValue("text", out var textValue)
                    ? textValue.StringValue
                    : string.Empty;
                return (Source: source, Text: text);
            }).ToArray();
            if (retrieved.Length == 0)
            {
                _indexedCorpusHash = null;
                throw new InvalidOperationException("The authorized document index version is unavailable. Retry the request.");
            }
            var context = string.Join("\n\n", retrieved.Select(item => $"Source: {doc_reader.Application.Services.DocumentLinks.DisplayName(item.Source)}\n{item.Text}"));
            var systemPrompt = $"""
                Answer using only the retrieved context from the documents folder. Use prior chat turns only to understand the current question.
                If the answer is not supported by the retrieved context, say you do not know. Cite the source filename for relevant facts.
                Keep titles and names in their original languages. Explain clearly in Russian.

                Retrieved document context:
                {context}
                """;

            await ValidateRequestAsync(documents, validateAccess, cancellationToken);
            var answer = await GenerateConversationAnswerAsync(
                userQuestion,
                history,
                SystemPrompt(systemPrompt, settings),
                contextTokens,
                cancellationToken, settings);
            await ValidateRequestAsync(documents, validateAccess, cancellationToken);
            var sources = retrieved.Select(item => item.Source)
                .Where(source => !string.IsNullOrWhiteSpace(source))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            return new ChatAnswer(answer, true, documents.Count, sources);
        }
        finally
        {
            _indexGate.Release();
        }
    }

    internal async Task IngestDocumentsAsync(
        IReadOnlyList<SourceDocument> documents,
        CancellationToken cancellationToken = default, Func<CancellationToken, Task>? validateAccess = null)
    {
        var chunks = documents
            .SelectMany(document => ChunkText(document.Text, _options.Rag.ChunkSize, _options.Rag.Overlap)
                .Select((text, ordinal) => new DocumentChunk(document.Source, text, IndexKey(document), Identity(document), ordinal)))
            .ToList();
        if (chunks.Count == 0)
        {
            throw new InvalidOperationException("The documents folder contains no readable text.");
        }

        foreach (var chunkBatch in chunks.Chunk(_options.Rag.EmbeddingBatchSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await ValidateRequestAsync(documents, validateAccess, cancellationToken);
            OllamaSharp.Models.EmbedResponse embeddings;
            try
            {
                embeddings = await _ollama.EmbedAsync(new OllamaSharp.Models.EmbedRequest
                {
                    Model = _options.Model.EmbeddingModel,
                    Input = chunkBatch.Select(chunk => chunk.Text).ToList(),
                    Options = new OllamaSharp.Models.RequestOptions { NumGpu = _options.Model.GpuLayers }
                }, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                throw new InvalidOperationException("Ollama failed to embed document text: " + exception.Message, exception);
            }

            if (embeddings.Embeddings.Count != chunkBatch.Length)
            {
                throw new InvalidOperationException(
                    $"Ollama returned {embeddings.Embeddings.Count} embeddings for {chunkBatch.Length} document chunks.");
            }

            var points = chunkBatch.Select((chunk, index) => new PointStruct
            {
                Id = new PointId { Uuid = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(chunk.Key + ":" + chunk.Ordinal))[..16]).ToString() },
                Vectors = embeddings.Embeddings[index].ToArray(),
                Payload =
                {
                    ["text"] = chunk.Text,
                    ["source"] = chunk.Source,
                    ["document_key"] = chunk.Key,
                    ["document_identity"] = chunk.Identity
                }
            }).ToList();

            await ValidateRequestAsync(documents, validateAccess, cancellationToken);
            try
            {
                await _qdrant.UpsertAsync(_options.Vector.Collection, points, cancellationToken: cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                throw new InvalidOperationException("Qdrant failed to store document embeddings: " + exception.Message, exception);
            }
        }
        foreach (var document in documents)
        {
            await ValidateRequestAsync(documents, validateAccess, cancellationToken);
            var obsolete = new Filter();
            obsolete.Must.Add(Conditions.MatchKeyword("document_identity", Identity(document)));
            obsolete.MustNot.Add(Conditions.MatchKeyword("document_key", IndexKey(document)));
            await _qdrant.DeleteAsync(_options.Vector.Collection, obsolete, wait: true, cancellationToken: cancellationToken);
        }
    }

    // --- QUERY PHASE ---
    private async Task<string> QueryIndexedAsync(string userQuestion, IReadOnlyList<SourceDocument> documents, CancellationToken cancellationToken, Func<CancellationToken, Task>? validateAccess)
    {
        var queryEmbedding = await _ollama.EmbedAsync(new OllamaSharp.Models.EmbedRequest
        {
            Model = _options.Model.EmbeddingModel,
            Input = new List<string> { userQuestion },
            Options = new OllamaSharp.Models.RequestOptions { NumGpu = _options.Model.GpuLayers }
        }, cancellationToken);

        await ValidateRequestAsync(documents, validateAccess, cancellationToken);
        var searchResult = await _qdrant.QueryAsync(
            _options.Vector.Collection,
            queryEmbedding.Embeddings[0].ToArray(),
            filter: ScopeFilter(documents),
            limit: (ulong)_options.Rag.SearchLimit,
            payloadSelector: true,
            cancellationToken: cancellationToken);

        var keys = documents.Select(IndexKey).ToHashSet(StringComparer.Ordinal);
        var scopedPoints = searchResult.Where(point => point.Payload.TryGetValue("document_key", out var key) && keys.Contains(key.StringValue)).ToArray();
        if (scopedPoints.Length == 0)
        {
            _indexedCorpusHash = null;
            throw new InvalidOperationException("The authorized document index version is unavailable. Retry the request.");
        }
        var context = string.Join("\n\n", scopedPoints.Select(point =>
        {
            var source = point.Payload.TryGetValue("source", out var sourceValue)
                ? sourceValue.StringValue
                : "unknown document";
            var text = point.Payload.TryGetValue("text", out var textValue)
                ? textValue.StringValue
                : string.Empty;
            return $"Source: {doc_reader.Application.Services.DocumentLinks.DisplayName(source)}\n{text}";
        }));

        var prompt = $"""
            Answer the question based only on the following context from the documents folder.
            If the answer is not in the context, state that you don't know.
            Cite the source filename for each relevant fact.
            Write titles and names in their languages. 
            Explanain details explicitly in russian language.
            Do not send empty responces. If you don't have any info explicitly state that.

            Context:
            {context}

            Question: {userQuestion}
            """;

        await ValidateRequestAsync(documents, validateAccess, cancellationToken);
        var answer = await GenerateAnswerAsync(prompt, cancellationToken);
        await ValidateRequestAsync(documents, validateAccess, cancellationToken);
        return answer;
    }

    private async Task<string> GenerateAnswerAsync(string prompt, CancellationToken cancellationToken)
    {
        var responseBuilder = new System.Text.StringBuilder();
        await foreach (var stream in _ollama.GenerateAsync(new OllamaSharp.Models.GenerateRequest
        {
            Model = _options.Model.ChatModel,
            Prompt = prompt,
            Stream = false,
            KeepAlive = _keepAlive,
            Options = new OllamaSharp.Models.RequestOptions { NumGpu = _options.Model.GpuLayers, NumCtx = _contextLength }
        }, cancellationToken))
        {
            if (stream?.Response != null)
            {
                responseBuilder.Append(stream.Response);
            }
        }

        return responseBuilder.ToString();
    }

    private async Task<string> GenerateConversationAnswerAsync(
        string userQuestion,
        IReadOnlyList<ConversationTurn> history,
        string systemPrompt,
        int? contextTokens,
        CancellationToken cancellationToken, AgentGenerationSettings? settings = null)
    {
        var messages = new List<OllamaSharp.Models.Chat.Message>
        {
            new(new OllamaSharp.Models.Chat.ChatRole("system"), systemPrompt)
        };
        messages.AddRange(history.Select(turn => new OllamaSharp.Models.Chat.Message(
            new OllamaSharp.Models.Chat.ChatRole(turn.Role),
            turn.Content)));
        messages.Add(new OllamaSharp.Models.Chat.Message(
            new OllamaSharp.Models.Chat.ChatRole("user"),
            userQuestion));

        var responseBuilder = new System.Text.StringBuilder();
        await foreach (var stream in _ollama.ChatAsync(new OllamaSharp.Models.Chat.ChatRequest
        {
            Model = settings?.Model ?? _options.Model.ChatModel,
            Messages = messages,
            Stream = false,
            KeepAlive = _keepAlive,
            Options = new OllamaSharp.Models.RequestOptions { NumGpu = _options.Model.GpuLayers, NumCtx = settings?.ContextTokens ?? contextTokens ?? _contextLength, Temperature = (float?)settings?.Temperature, NumPredict = settings?.MaxOutputTokens }
        }, cancellationToken))
        {
            if (stream?.Message?.ToolCalls?.Any() == true) throw new InvalidOperationException("External tools are unavailable.");
            if (!string.IsNullOrEmpty(stream?.Message?.Content))
            {
                responseBuilder.Append(stream.Message.Content);
            }
        }

        return responseBuilder.ToString();
    }

    private static string SystemPrompt(string baseline, AgentGenerationSettings? settings) => settings is null ? baseline :
        settings.SystemInstructions + "\n\nResponse format:\n" + settings.ResponseFormat + "\n\n" + baseline +
        "\n\nExternal tools are unavailable. Do not claim to have executed tools or external actions.";
    // --- CHUNKING LOGIC ---
    private List<string> ChunkText(string text, int chunkSize, int overlap)
    {
        return doc_reader.Infrastructure.Documents.DocumentTextSplitter.Split(text, chunkSize, overlap);
    }

    private sealed record DocumentChunk(string Source, string Text, string Key, string Identity, int Ordinal);

    private static string Identity(SourceDocument document) => document.DocumentId?.ToString("N") ?? document.Source;

    internal string IndexKey(SourceDocument document) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
        Identity(document) + "\0" + (document.ContentHash ?? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(document.Text)))) + "\0" +
        _options.Model.EmbeddingModel + "\0" + _options.Vector.Dimensions + "\0" + _options.Rag.ChunkSize + "\0" + _options.Rag.Overlap)));

    internal Filter ScopeFilter(IReadOnlyList<SourceDocument> documents)
    {
        if (documents.Count == 0) throw new ResourceAccessDeniedException();
        var filter = new Filter();
        foreach (var key in documents.Select(IndexKey).Distinct()) filter.Should.Add(Conditions.MatchKeyword("document_key", key));
        return filter;
    }

    private async Task ValidateRequestAsync(IReadOnlyList<SourceDocument> documents, Func<CancellationToken, Task>? validateAccess, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (validateAccess is not null) await validateAccess(token);
        if (documents.Count > 0) await ValidateScopeAsync(documents, token);
    }
    private Task ValidateScopeAsync(IReadOnlyList<SourceDocument> documents, CancellationToken token)
    {
        if (_scopeValidator is not null) return _scopeValidator.ValidateAsync(documents, token);
        throw new ResourceAccessDeniedException();
    }

    private static string ComputeCorpusHash(IReadOnlyList<SourceDocument> documents)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var document in documents)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(document.DocumentId?.ToString() ?? ""));
            hash.AppendData(Encoding.UTF8.GetBytes(document.ContentHash ?? ""));
            hash.AppendData(Encoding.UTF8.GetBytes(document.Source));
            hash.AppendData(new byte[] { 0 });
            hash.AppendData(Encoding.UTF8.GetBytes(document.Text));
            hash.AppendData(new byte[] { 0 });
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private sealed class OllamaErrorHandler : DelegatingHandler
    {
        public OllamaErrorHandler() : base(new HttpClientHandler())
        {
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return response;
            }

            var statusCode = response.StatusCode;
            var reasonPhrase = response.ReasonPhrase;
            var body = response.Content is null
                ? string.Empty
                : await response.Content.ReadAsStringAsync(cancellationToken);
            response.Dispose();

            const int maxErrorBodyLength = 2000;
            if (body.Length > maxErrorBodyLength)
            {
                body = body[..maxErrorBodyLength] + "…";
            }

            var endpoint = request.RequestUri?.AbsolutePath ?? "unknown endpoint";
            var detail = string.IsNullOrWhiteSpace(body) ? reasonPhrase : body;
            throw new HttpRequestException(
                $"Ollama {request.Method} {endpoint} returned HTTP {(int)statusCode} ({reasonPhrase}): {detail}",
                inner: null,
                statusCode);
        }
    }
}
