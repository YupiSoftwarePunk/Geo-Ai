using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Linq;
using System.Threading.Tasks;
using doc_reader.Application.Models;
using OllamaSharp;
using Qdrant.Client;
using Qdrant.Client.Grpc;

namespace doc_reader.Infrastructure.AI;

public class RagPipeline : doc_reader.Application.Contracts.IAnswerGenerator
{
    private readonly OllamaApiClient _ollama;
    private readonly OllamaApiClient[] _generationWorkers;
    private readonly int[] _activeGenerations;
    private readonly object _workerGate = new();
    private readonly QdrantClient _qdrant;
    private readonly int _contextLength;
    private readonly string _keepAlive;
    private readonly SemaphoreSlim _indexGate = new(1, 1);
    private string? _indexedCorpusHash;
    private readonly doc_reader.Infrastructure.Configuration.BackendOptions _options;

    public RagPipeline(doc_reader.Infrastructure.Configuration.BackendOptions options) : this(options, new OllamaErrorHandler()) { }

    internal RagPipeline(doc_reader.Infrastructure.Configuration.BackendOptions options, HttpMessageHandler modelHandler, QdrantClient? vectorClient = null)
    {
        _options = options;
        _contextLength = options.Model.ContextLength;
        _keepAlive = options.Model.KeepAlive;
        _generationWorkers = options.OllamaWorkerEndpoints.Select(endpoint =>
            new OllamaApiClient(new HttpClient(modelHandler, disposeHandler: false)
            {
                BaseAddress = endpoint,
                Timeout = options.Model.RequestTimeout
            })).ToArray();
        _activeGenerations = new int[_generationWorkers.Length];
        _ollama = _generationWorkers[0];
        _qdrant = vectorClient ?? new QdrantClient(options.Endpoints.QdrantHost, options.Endpoints.QdrantGrpcPort);
    }

    public async Task RecreateCollectionAsync(CancellationToken cancellationToken = default)
    {
        if (await _qdrant.CollectionExistsAsync(_options.Vector.Collection, cancellationToken))
        {
            await _qdrant.DeleteCollectionAsync(_options.Vector.Collection, cancellationToken: cancellationToken);
        }

        await _qdrant.CreateCollectionAsync(
            _options.Vector.Collection,
            new VectorParams { Size = (ulong)_options.Vector.Dimensions, Distance = Distance.Cosine },
            cancellationToken: cancellationToken);
    }

    public async Task<string> QueryDocumentsAsync(
        string userQuestion,
        IReadOnlyList<SourceDocument> documents,
        CancellationToken cancellationToken = default)
    {
        string prompt;
        await _indexGate.WaitAsync(cancellationToken);
        try
        {
            var corpusHash = ComputeCorpusHash(documents);
            if (!string.Equals(corpusHash, _indexedCorpusHash, StringComparison.Ordinal))
            {
                await RecreateCollectionAsync(cancellationToken);
                await IngestDocumentsAsync(documents, cancellationToken);
                _indexedCorpusHash = corpusHash;
            }

            prompt = await BuildIndexedPromptAsync(userQuestion, cancellationToken);
        }
        finally
        {
            _indexGate.Release();
        }
        return await GenerateAnswerAsync(prompt, cancellationToken);
    }

    public Task<string> QueryModelAsync(string userPrompt, CancellationToken cancellationToken = default)
    {
        var prompt = $"""
            Answer the user's request directly using your general knowledge. Do not use or refer to the documents folder.

            User request:
            {userPrompt}
            """;
        return GenerateAnswerAsync(prompt, cancellationToken);
    }

    public async Task<ChatAnswer> AnswerInConversationAsync(
        string userQuestion,
        IReadOnlyList<ConversationTurn> history,
        bool useDocuments,
        IReadOnlyList<SourceDocument> documents,
        int? contextTokens = null,
        CancellationToken cancellationToken = default,
        Func<string, CancellationToken, Task>? onDelta = null)
    {
        if (!useDocuments)
        {
            var answerWithoutDocuments = await GenerateConversationAnswerAsync(
                userQuestion,
                history,
                "Answer the user's request directly using your general knowledge. Do not use or refer to any documents.",
                contextTokens,
                cancellationToken,
                onDelta);
            return new ChatAnswer(answerWithoutDocuments, false, 0, Array.Empty<string>());
        }

        if (documents.Count == 0)
        {
            throw new InvalidOperationException("The documents folder contains no readable text.");
        }

        string systemPrompt;
        string[] sources;
        await _indexGate.WaitAsync(cancellationToken);
        try
        {
            var corpusHash = ComputeCorpusHash(documents);
            if (!string.Equals(corpusHash, _indexedCorpusHash, StringComparison.Ordinal))
            {
                await RecreateCollectionAsync(cancellationToken);
                await IngestDocumentsAsync(documents, cancellationToken);
                _indexedCorpusHash = corpusHash;
            }

            var retrievalQuery = string.Join("\n", history.TakeLast(6)
                .Select(turn => $"{turn.Role}: {turn.Content}")
                .Append($"user: {userQuestion}"));
            var queryEmbedding = await _ollama.EmbedAsync(new OllamaSharp.Models.EmbedRequest
            {
                Model = _options.Model.EmbeddingModel,
                Input = new List<string> { retrievalQuery },
                Options = new OllamaSharp.Models.RequestOptions { NumGpu = _options.Model.GpuLayers }
            }, cancellationToken);

            var searchResult = await _qdrant.QueryAsync(
                _options.Vector.Collection,
                queryEmbedding.Embeddings[0].ToArray(),
                limit: (ulong)_options.Rag.SearchLimit,
                payloadSelector: true,
                cancellationToken: cancellationToken);

            var retrieved = searchResult.Select(point =>
            {
                var source = point.Payload.TryGetValue("source", out var sourceValue)
                    ? sourceValue.StringValue
                    : "unknown document";
                var text = point.Payload.TryGetValue("text", out var textValue)
                    ? textValue.StringValue
                    : string.Empty;
                return (Source: source, Text: text);
            }).ToArray();
            var context = string.Join("\n\n", retrieved.Select(item => $"Source: {item.Source}\n{item.Text}"));
            systemPrompt = $"""
                Answer using only the retrieved context from the documents folder. Use prior chat turns only to understand the current question.
                If the answer is not supported by the retrieved context, say you do not know. Cite the source filename for relevant facts.
                Keep titles and names in their original languages. Explain clearly in Russian.

                Retrieved document context:
                {context}
                """;

            sources = retrieved.Select(item => item.Source)
                .Where(source => !string.IsNullOrWhiteSpace(source))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        finally
        {
            _indexGate.Release();
        }
        // The prompt and source list are now a private snapshot. Another user
        // may retrieve/reindex while this request streams its model answer.
        var answer = await GenerateConversationAnswerAsync(
            userQuestion, history, systemPrompt, contextTokens, cancellationToken, onDelta);
        return new ChatAnswer(answer, true, documents.Count, sources);
    }

    internal async Task IngestDocumentsAsync(
        IReadOnlyList<SourceDocument> documents,
        CancellationToken cancellationToken = default)
    {
        var chunks = documents
            .SelectMany(document => ChunkText(document.Text, _options.Rag.ChunkSize, _options.Rag.Overlap)
                .Select(text => new DocumentChunk(document.Source, text)))
            .ToList();
        if (chunks.Count == 0)
        {
            throw new InvalidOperationException("The documents folder contains no readable text.");
        }

        foreach (var chunkBatch in chunks.Chunk(_options.Rag.EmbeddingBatchSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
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
                Id = new PointId { Uuid = Guid.NewGuid().ToString() },
                Vectors = embeddings.Embeddings[index].ToArray(),
                Payload =
                {
                    ["text"] = chunk.Text,
                    ["source"] = chunk.Source
                }
            }).ToList();

            try
            {
                await _qdrant.UpsertAsync(_options.Vector.Collection, points, cancellationToken: cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                throw new InvalidOperationException("Qdrant failed to store document embeddings: " + exception.Message, exception);
            }
        }
    }

    // --- QUERY PHASE ---
    private async Task<string> BuildIndexedPromptAsync(string userQuestion, CancellationToken cancellationToken)
    {
        var queryEmbedding = await _ollama.EmbedAsync(new OllamaSharp.Models.EmbedRequest
        {
            Model = _options.Model.EmbeddingModel,
            Input = new List<string> { userQuestion },
            Options = new OllamaSharp.Models.RequestOptions { NumGpu = _options.Model.GpuLayers }
        }, cancellationToken);

        var searchResult = await _qdrant.QueryAsync(
            _options.Vector.Collection,
            queryEmbedding.Embeddings[0].ToArray(),
            limit: (ulong)_options.Rag.SearchLimit,
            payloadSelector: true,
            cancellationToken: cancellationToken);

        var context = string.Join("\n\n", searchResult.Select(point =>
        {
            var source = point.Payload.TryGetValue("source", out var sourceValue)
                ? sourceValue.StringValue
                : "unknown document";
            var text = point.Payload.TryGetValue("text", out var textValue)
                ? textValue.StringValue
                : string.Empty;
            return $"Source: {source}\n{text}";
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

        return prompt;
    }

    private Task<string> GenerateAnswerAsync(string prompt, CancellationToken cancellationToken) => WithGenerationWorkerAsync(async ollama =>
    {
        var responseBuilder = new System.Text.StringBuilder();
        await foreach (var stream in ollama.GenerateAsync(new OllamaSharp.Models.GenerateRequest
        {
            Model = _options.Model.ChatModel,
            Prompt = prompt,
            Stream = false,
            Think = _options.Model.Think,
            KeepAlive = _keepAlive,
            Options = new OllamaSharp.Models.RequestOptions { NumGpu = _options.Model.GpuLayers, NumCtx = _contextLength }
        }, cancellationToken))
        {
            if (stream?.Response != null)
            {
                responseBuilder.Append(stream.Response);
            }
        }

        return RequireAnswer(responseBuilder.ToString());
    });

    private async Task<string> GenerateConversationAnswerAsync(
        string userQuestion,
        IReadOnlyList<ConversationTurn> history,
        string systemPrompt,
        int? contextTokens,
        CancellationToken cancellationToken,
        Func<string, CancellationToken, Task>? onDelta)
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

        return await WithGenerationWorkerAsync(async ollama =>
        {
            var responseBuilder = new System.Text.StringBuilder();
            var completed = false;
            await foreach (var stream in ollama.ChatAsync(new OllamaSharp.Models.Chat.ChatRequest
            {
                Model = _options.Model.ChatModel,
                Messages = messages,
                Stream = true,
                Think = _options.Model.Think,
                KeepAlive = _keepAlive,
                Options = new OllamaSharp.Models.RequestOptions { NumGpu = _options.Model.GpuLayers, NumCtx = contextTokens ?? _contextLength }
            }, cancellationToken))
            {
                if (stream?.Done == true) completed = true;
                if (!string.IsNullOrEmpty(stream?.Message?.Content))
                {
                    responseBuilder.Append(stream.Message.Content);
                    if (onDelta is not null) await onDelta(stream.Message.Content, cancellationToken);
                }
            }

            if (!completed) throw new InvalidOperationException("The model stream ended before completion.");
            return RequireAnswer(responseBuilder.ToString());
        });
    }

    private async Task<string> WithGenerationWorkerAsync(Func<OllamaApiClient, Task<string>> generate)
    {
        int worker;
        lock (_workerGate)
        {
            worker = Array.IndexOf(_activeGenerations, _activeGenerations.Min());
            _activeGenerations[worker]++;
        }
        try { return await generate(_generationWorkers[worker]); }
        finally { lock (_workerGate) _activeGenerations[worker]--; }
    }

    private static string RequireAnswer(string answer) => !string.IsNullOrWhiteSpace(answer)
        ? answer : throw new InvalidOperationException("The model completed without an answer.");

    // --- CHUNKING LOGIC ---
    private List<string> ChunkText(string text, int chunkSize, int overlap)
    {
        var chunks = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return chunks;

        int start = 0;
        while (start < text.Length)
        {
            int end = (int)Math.Min((long)start + chunkSize, text.Length);

            // Пытаемся найти последний пробел в пределах окна, чтобы не разрывать слова
            if (end < text.Length)
            {
                int lastWhitespace = end - 1;
                while (lastWhitespace > start && !char.IsWhiteSpace(text[lastWhitespace]))
                {
                    lastWhitespace--;
                }

                if (lastWhitespace > start)
                {
                    end = lastWhitespace;
                }
            }

            string chunk = text.Substring(start, end - start).Trim();

            if (chunk.Length > 0)
            {
                chunks.Add(chunk);
            }

            // Сдвигаем начало следующего чанка с учетом перекрытия
            if (end == text.Length)
            {
                break;
            }

            start = Math.Max(start + 1, end - overlap);

            // Защита от бесконечного цикла, если текст короче перекрытия
            if (start >= text.Length) break;
        }
        return chunks;
    }

    private sealed record DocumentChunk(string Source, string Text);

    private static string ComputeCorpusHash(IReadOnlyList<SourceDocument> documents)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var document in documents)
        {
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
