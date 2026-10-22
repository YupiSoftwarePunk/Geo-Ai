using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Linq;
using System.Threading.Tasks;
using doc_reader.Models;
using OllamaSharp;
using Qdrant.Client;
using Qdrant.Client.Grpc;

public class RagPipeline
{
    private readonly OllamaApiClient _ollama;
    private readonly QdrantClient _qdrant;
    private readonly int _contextLength;
    private readonly string _keepAlive;
    private readonly SemaphoreSlim _indexGate = new(1, 1);
    private string? _indexedCorpusHash;
    private const string CollectionName = "documents";
    private const string LlmModel = "qwen3.5:4b";
    private const string EmbeddingModel = "nomic-embed-text";
    private const int GpuLayerCount = 999;

    // Параметры чанкинга: 500 символов с перекрытием 50 символов
    private const int ChunkSize = 500;
    private const int Overlap = 50;
    private const int EmbeddingBatchSize = 24;

    public RagPipeline(IConfiguration configuration)
    {
        _contextLength = Math.Min(configuration.GetValue<int?>("OLLAMA_CONTEXT_LENGTH") ?? 4096, 4096);
        if (_contextLength <= 0)
        {
            throw new InvalidOperationException("OLLAMA_CONTEXT_LENGTH must be a positive token count.");
        }
        // Retain the runner (and its reusable context cache) between requests.
        // Ollama may still evict it under memory pressure; history remains in PostgreSQL.
        _keepAlive = configuration["OLLAMA_KEEP_ALIVE"] ?? "-1m";
        var ollamaUrl = Environment.GetEnvironmentVariable("OLLAMA_URL") ?? "http://localhost:11434";
        var qdrantHost = Environment.GetEnvironmentVariable("QDRANT_HOST") ?? "localhost";
        var qdrantPort = int.TryParse(Environment.GetEnvironmentVariable("QDRANT_GRPC_PORT"), out var configuredPort)
            ? configuredPort
            : 6334;

        var ollamaHttpClient = new HttpClient(new OllamaErrorHandler())
        {
            BaseAddress = new Uri(ollamaUrl),
            Timeout = System.Threading.Timeout.InfiniteTimeSpan
        };
        _ollama = new OllamaApiClient(ollamaHttpClient);
        _qdrant = new QdrantClient(qdrantHost, qdrantPort);
    }

    public async Task RecreateCollectionAsync(CancellationToken cancellationToken = default)
    {
        if (await _qdrant.CollectionExistsAsync(CollectionName, cancellationToken))
        {
            await _qdrant.DeleteCollectionAsync(CollectionName, cancellationToken: cancellationToken);
        }

        await _qdrant.CreateCollectionAsync(
            CollectionName,
            new VectorParams { Size = 768, Distance = Distance.Cosine },
            cancellationToken: cancellationToken);
    }

    internal async Task<string> QueryDocumentsAsync(
        string userQuestion,
        IReadOnlyList<SourceDocument> documents,
        CancellationToken cancellationToken = default)
    {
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

            return await QueryIndexedAsync(userQuestion, cancellationToken);
        }
        finally
        {
            _indexGate.Release();
        }
    }

    internal Task<string> QueryModelAsync(string userPrompt, CancellationToken cancellationToken = default)
    {
        var prompt = $"""
            Answer the user's request directly using your general knowledge. Do not use or refer to the documents folder.

            User request:
            {userPrompt}
            """;
        return GenerateAnswerAsync(prompt, cancellationToken);
    }

    internal async Task<ChatAnswer> AnswerInConversationAsync(
        string userQuestion,
        IReadOnlyList<ConversationTurn> history,
        bool useDocuments,
        IReadOnlyList<SourceDocument> documents,
        int? contextTokens = null,
        CancellationToken cancellationToken = default)
    {
        if (!useDocuments)
        {
            var answerWithoutDocuments = await GenerateConversationAnswerAsync(
                userQuestion,
                history,
                "Answer the user's request directly using your general knowledge. Do not use or refer to any documents.",
                contextTokens,
                cancellationToken);
            return new ChatAnswer(answerWithoutDocuments, false, 0, Array.Empty<string>());
        }

        if (documents.Count == 0)
        {
            throw new InvalidOperationException("The documents folder contains no readable text.");
        }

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
                Model = EmbeddingModel,
                Input = new List<string> { retrievalQuery },
                Options = new OllamaSharp.Models.RequestOptions { NumGpu = GpuLayerCount }
            }, cancellationToken);

            var searchResult = await _qdrant.SearchAsync(
                CollectionName,
                queryEmbedding.Embeddings[0].ToArray(),
                limit: 5,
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
            var systemPrompt = $"""
                Answer using only the retrieved context from the documents folder. Use prior chat turns only to understand the current question.
                If the answer is not supported by the retrieved context, say you do not know. Cite the source filename for relevant facts.
                Keep titles and names in their original languages. Explain clearly in Russian.

                Retrieved document context:
                {context}
                """;

            var answer = await GenerateConversationAnswerAsync(
                userQuestion,
                history,
                systemPrompt,
                contextTokens,
                cancellationToken);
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
        CancellationToken cancellationToken = default)
    {
        var chunks = documents
            .SelectMany(document => ChunkText(document.Text, ChunkSize, Overlap)
                .Select(text => new DocumentChunk(document.Source, text)))
            .ToList();
        if (chunks.Count == 0)
        {
            throw new InvalidOperationException("The documents folder contains no readable text.");
        }

        foreach (var chunkBatch in chunks.Chunk(EmbeddingBatchSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            OllamaSharp.Models.EmbedResponse embeddings;
            try
            {
                embeddings = await _ollama.EmbedAsync(new OllamaSharp.Models.EmbedRequest
                {
                    Model = EmbeddingModel,
                    Input = chunkBatch.Select(chunk => chunk.Text).ToList(),
                    Options = new OllamaSharp.Models.RequestOptions { NumGpu = GpuLayerCount }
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
                await _qdrant.UpsertAsync(CollectionName, points, cancellationToken: cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                throw new InvalidOperationException("Qdrant failed to store document embeddings: " + exception.Message, exception);
            }
        }
    }

    // --- QUERY PHASE ---
    private async Task<string> QueryIndexedAsync(string userQuestion, CancellationToken cancellationToken)
    {
        var queryEmbedding = await _ollama.EmbedAsync(new OllamaSharp.Models.EmbedRequest
        {
            Model = EmbeddingModel,
            Input = new List<string> { userQuestion },
            Options = new OllamaSharp.Models.RequestOptions { NumGpu = GpuLayerCount }
        }, cancellationToken);

        var searchResult = await _qdrant.SearchAsync(
            CollectionName,
            queryEmbedding.Embeddings[0].ToArray(),
            limit: 5,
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

        return await GenerateAnswerAsync(prompt, cancellationToken);
    }

    private async Task<string> GenerateAnswerAsync(string prompt, CancellationToken cancellationToken)
    {
        var responseBuilder = new System.Text.StringBuilder();
        await foreach (var stream in _ollama.GenerateAsync(new OllamaSharp.Models.GenerateRequest
        {
            Model = LlmModel,
            Prompt = prompt,
            Stream = false,
            KeepAlive = _keepAlive,
            Options = new OllamaSharp.Models.RequestOptions { NumGpu = GpuLayerCount, NumCtx = _contextLength }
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
        CancellationToken cancellationToken)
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
            Model = LlmModel,
            Messages = messages,
            Stream = false,
            KeepAlive = _keepAlive,
            Options = new OllamaSharp.Models.RequestOptions { NumGpu = GpuLayerCount, NumCtx = contextTokens ?? _contextLength }
        }, cancellationToken))
        {
            if (!string.IsNullOrEmpty(stream?.Message?.Content))
            {
                responseBuilder.Append(stream.Message.Content);
            }
        }

        return responseBuilder.ToString();
    }

    // --- CHUNKING LOGIC ---
    private List<string> ChunkText(string text, int chunkSize, int overlap)
    {
        var chunks = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return chunks;

        int start = 0;
        while (start < text.Length)
        {
            int end = Math.Min(start + chunkSize, text.Length);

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
