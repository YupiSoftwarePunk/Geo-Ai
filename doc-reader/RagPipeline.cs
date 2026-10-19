using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using OllamaSharp;
using Qdrant.Client;
using Qdrant.Client.Grpc;

public class RagPipeline
{
    private readonly OllamaApiClient _ollama;
    private readonly QdrantClient _qdrant;
    private const string CollectionName = "documents";
    private const string LlmModel = "llama3.2";
    private const string EmbeddingModel = "nomic-embed-text";

    // Параметры чанкинга: 500 символов с перекрытием 50 символов
    private const int ChunkSize = 500;
    private const int Overlap = 50;

    public RagPipeline()
    {
        var ollamaUrl = Environment.GetEnvironmentVariable("OLLAMA_URL") ?? "http://localhost:11434";
        var qdrantHost = Environment.GetEnvironmentVariable("QDRANT_HOST") ?? "localhost";
        var qdrantPort = int.TryParse(Environment.GetEnvironmentVariable("QDRANT_GRPC_PORT"), out var configuredPort)
            ? configuredPort
            : 6334;

        var ollamaHttpClient = new HttpClient(new OllamaErrorHandler())
        {
            BaseAddress = new Uri(ollamaUrl)
        };
        _ollama = new OllamaApiClient(ollamaHttpClient);
        _qdrant = new QdrantClient(qdrantHost, qdrantPort);
    }

    public async Task InitializeCollectionAsync()
    {
        if (!await _qdrant.CollectionExistsAsync(CollectionName))
        {
            await _qdrant.CreateCollectionAsync(CollectionName, new VectorParams { Size = 768, Distance = Distance.Cosine });
        }
    }

    // --- INGESTION PHASE ---
    public async Task IngestDocumentAsync(string documentText)
    {
        var chunks = ChunkText(documentText, ChunkSize, Overlap);
        if (chunks.Count == 0)
        {
            throw new InvalidOperationException("Документ не содержит текста для индексации.");
        }

        OllamaSharp.Models.EmbedResponse embeddings;
        try
        {
            embeddings = await _ollama.EmbedAsync(new OllamaSharp.Models.EmbedRequest
            {
                Model = EmbeddingModel,
                Input = chunks
            });
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new InvalidOperationException("Ollama failed to embed the document: " + exception.Message, exception);
        }

        var points = chunks.Select((chunk, index) => new PointStruct
        {
            Id = new PointId { Uuid = Guid.NewGuid().ToString() },
            Vectors = embeddings.Embeddings[index].ToArray(),
            Payload = { ["text"] = chunk }
        });

        try
        {
            await _qdrant.UpsertAsync(CollectionName, points.ToList());
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new InvalidOperationException("Qdrant failed to store the document embeddings: " + exception.Message, exception);
        }
    }

    // --- QUERY PHASE ---
    public async Task<string> QueryAsync(string userQuestion)
    {
        var queryEmbedding = await _ollama.EmbedAsync(new OllamaSharp.Models.EmbedRequest
        {
            Model = EmbeddingModel,
            Input = new List<string> { userQuestion }
        });

        var searchResult = await _qdrant.SearchAsync(
            CollectionName,
            queryEmbedding.Embeddings[0].ToArray(),
            limit: 3,
            payloadSelector: true);

        var context = string.Join("\n\n", searchResult.Select(p => p.Payload["text"].StringValue));

        var prompt = $"""
            Answer the question based ONLY on the following context. 
            If the answer is not in the context, state that you don't know.

            Context:
            {context}

            Question: {userQuestion}
            """;

        var responseBuilder = new System.Text.StringBuilder();
        await foreach (var stream in _ollama.GenerateAsync(new OllamaSharp.Models.GenerateRequest
        {
            Model = LlmModel,
            Prompt = prompt,
            Stream = false
        }))
        {
            if (stream?.Response != null)
            {
                responseBuilder.Append(stream.Response);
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
