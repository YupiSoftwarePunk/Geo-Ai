using doc_reader.Application.Contracts;
using doc_reader.Application.Models;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.AI;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Documents;
using Grpc.Core;
using Microsoft.Extensions.Configuration;
using Qdrant.Client;
using Qdrant.Client.Grpc;
using Xunit;
using DocumentEntity = doc_reader.Domain.Entities.Document;

namespace doc_reader.Tests;

public sealed class DocumentProvenanceIndexTests
{
    private static BackendOptions Options() => BackendOptions.Read(new ConfigurationBuilder().Build(), Path.GetTempPath())
        with
    { Vector = new("provenance-test", 4) };
    private static SourceDocument Document() => new("private/report.pdf", "evidence", Guid.NewGuid(), new string('a', 64), 1,
        Fragments: [new("evidence", 0, Guid.NewGuid(), 3, "Геология")], ExtractionKey: new string('b', 64),
        ModifiedAtUtc: new DateTime(2026, 11, 4, 0, 0, 0, DateTimeKind.Utc));

    [Fact]
    public async Task TypedCoordinatesAndVersionMetadataAreWrittenToActualUpsertPayload()
    {
        using var vectors = new Vectors(); using var model = new ConversationContextTests.Model();
        var document = Document();
        var pipeline = new RagPipeline(TestInferenceLimits.WithIndexing(Options()), model, vectors.Client);
        Assert.Equal(1, await pipeline.IndexAsync(document, _ => Task.CompletedTask, default));
        var point = Assert.Single(vectors.LastUpsert!.Points); var payload = point.Payload;
        Assert.Equal(document.DocumentId.ToString(), payload["document_id"].StringValue);
        Assert.Equal(document.Fragments![0].FragmentId.ToString(), payload["fragment_id"].StringValue);
        Assert.Equal(0, payload["fragment_ordinal"].IntegerValue);
        Assert.Equal(3, payload["page"].IntegerValue);
        Assert.Equal("Геология", payload["section"].StringValue);
        Assert.Equal(document.ContentHash, payload["content_hash"].StringValue);
        Assert.Equal(document.ExtractionKey, payload["extraction_key"].StringValue);
        Assert.Equal(document.ModifiedAtUtc!.Value.ToString("O"), payload["modified_at_utc"].StringValue);
        Assert.Equal(point.Id.Uuid, payload["chunk_id"].StringValue);
        Assert.Equal(pipeline.IndexKey(document), payload["document_key"].StringValue);
        var id = point.Id.Uuid;
        await pipeline.IndexAsync(document, _ => Task.CompletedTask, default);
        Assert.Equal(id, Assert.Single(vectors.LastUpsert.Points).Id.Uuid);
    }

    [Fact]
    public async Task PlainTextDoesNotInventPageSectionOrCatalogFragmentId()
    {
        using var vectors = new Vectors(); using var model = new ConversationContextTests.Model();
        await new RagPipeline(TestInferenceLimits.WithIndexing(Options()), model, vectors.Client).IndexAsync(new("source.txt", "text"), _ => Task.CompletedTask, default);
        var payload = Assert.Single(vectors.LastUpsert!.Points).Payload;
        foreach (var field in new[] { "page", "section", "fragment_id", "document_id", "content_hash", "extraction_key", "modified_at_utc" })
            Assert.False(payload.ContainsKey(field));
        Assert.Equal(0, payload["fragment_ordinal"].IntegerValue);
        Assert.True(Guid.TryParse(payload["chunk_id"].StringValue, out _));
    }

    [Fact]
    public void CoordinateChangesInvalidateIndexIdentityWithoutChangingFileText()
    {
        var pipeline = new RagPipeline(Options()); var document = Document();
        foreach (var change in new[]
        {
            document with { Fragments = [document.Fragments![0] with { Page = 4 }] },
            document with { Fragments = [document.Fragments![0] with { Section = "Другой раздел" }] },
            document with { Fragments = [document.Fragments![0] with { Ordinal = 1 }] },
            document with { Fragments = [document.Fragments![0] with { FragmentId = Guid.NewGuid() }] },
            document with { ExtractionKey = new string('c', 64) }
        }) Assert.NotEqual(pipeline.IndexKey(document), pipeline.IndexKey(change));
    }

    [Fact]
    public void ChangingEmbeddingModelChangesIndexIdentityEvenAtSameDimension()
    {
        var options = Options(); var document = Document();
        var original = new RagPipeline(options);
        var replacement = new RagPipeline(options with { Model = options.Model with { EmbeddingModel = "other-model" } });
        Assert.NotEqual(original.IndexKey(document), replacement.IndexKey(document));
    }

    [Fact]
    public async Task ChangedCoordinatesRequireCompletedIndexBeforeSearch()
    {
        using var vectors = new Vectors(); using var model = new ConversationContextTests.Model();
        var pipeline = new RagPipeline(TestInferenceLimits.WithIndexing(Options()), model, new Scope(), vectors.Client);
        var document = Document();
        await pipeline.IndexAsync(document, _ => Task.CompletedTask, default);
        await pipeline.AnswerInConversationAsync("question", [], true, [document]);
        var changed = document with { Fragments = [document.Fragments![0] with { Page = 4 }] };
        await Assert.ThrowsAsync<InvalidOperationException>(() => pipeline.AnswerInConversationAsync("question", [], true, [changed]));
        Assert.Equal(1, vectors.Inner.IndexBuilds);
        await pipeline.IndexAsync(changed, _ => Task.CompletedTask, default);
        await pipeline.AnswerInConversationAsync("question", [], true, [changed]);
        Assert.Equal(2, vectors.Inner.IndexBuilds);
        Assert.Equal(4, Assert.Single(vectors.LastUpsert!.Points).Payload["page"].IntegerValue);
    }

    [Fact]
    public async Task RegisteredDocumentDoesNotRecreateMissingIndexDuringSearch()
    {
        using var vectors = new Vectors(); using var model = new ConversationContextTests.Model();
        var pipeline = new RagPipeline(TestInferenceLimits.WithIndexing(Options()), model, new Scope(), vectors.Client);
        await Assert.ThrowsAsync<InvalidOperationException>(() => pipeline.AnswerInConversationAsync("question", [], true, [Document()]));
        Assert.Equal(0, model.EmbedCalls);
        Assert.Equal(0, model.GenerationCalls);
        Assert.Null(vectors.LastUpsert);
    }

    [Fact]
    public async Task PartialIndexIsNotSentToModelAndCanBeRepaired()
    {
        using var vectors = new Vectors { CountOverride = 1 }; using var model = new ConversationContextTests.Model();
        var pipeline = new RagPipeline(TestInferenceLimits.WithIndexing(Options()), model, new Scope(), vectors.Client);
        var document = Document() with { Fragments = [new("first", 0), new("second", 1)] };
        await Assert.ThrowsAsync<InvalidOperationException>(() => pipeline.AnswerInConversationAsync("question", [], true, [document]));
        Assert.Equal(0, model.GenerationCalls);
        await pipeline.IndexAsync(document, _ => Task.CompletedTask, default);
        vectors.CountOverride = null;
        var answer = await pipeline.AnswerInConversationAsync("question", [], true, [document]);
        Assert.True(answer.UsedDocuments);
        Assert.Equal(1, model.GenerationCalls);
    }

    [Theory]
    [InlineData(-1, null)]
    [InlineData(0, 0)]
    [InlineData(0, -1)]
    public async Task InvalidCoordinatesFailBeforeEmbeddingOrUpsert(int ordinal, int? page)
    {
        using var vectors = new Vectors(); using var model = new ConversationContextTests.Model();
        var document = Document() with { Fragments = [new("text", ordinal, Page: page)] };
        await Assert.ThrowsAsync<InvalidOperationException>(() => new RagPipeline(TestInferenceLimits.WithIndexing(Options()), model, vectors.Client)
            .IndexAsync(document, _ => Task.CompletedTask, default));
        Assert.Equal(0, model.EmbedCalls); Assert.Null(vectors.LastUpsert);
    }

    [Fact]
    public async Task DuplicateOrdinalsCannotOverwriteAnotherChunk()
    {
        using var vectors = new Vectors(); using var model = new ConversationContextTests.Model();
        var document = Document() with { Fragments = [new("first", 0), new("second", 0)] };
        await Assert.ThrowsAsync<InvalidOperationException>(() => new RagPipeline(TestInferenceLimits.WithIndexing(Options()), model, vectors.Client)
            .IndexAsync(document, _ => Task.CompletedTask, default));
        Assert.Equal(0, model.EmbedCalls); Assert.Null(vectors.LastUpsert);
    }

    [Fact]
    public async Task IndexingSplitsEmbeddingAndUpsertRequestsIntoConfiguredBatches()
    {
        using var vectors = new Vectors(); using var model = new ConversationContextTests.Model();
        var options = Options() with { Rag = Options().Rag with { EmbeddingBatchSize = 2 } };
        var document = Document() with
        {
            Fragments = Enumerable.Range(0, 5).Select(i => new SourceFragment($"Русский текст {i}", i)).ToArray()
        };
        var pipeline = new RagPipeline(TestInferenceLimits.WithIndexing(options), model, vectors.Client);
        await pipeline.IndexAsync(document, _ => Task.CompletedTask, default);
        Assert.Equal(3, model.EmbedCalls);
        Assert.Equal(new[] { 2, 2, 1 }, vectors.BatchSizes);
        var ids = vectors.PointIds.ToArray();
        Assert.Equal(5, ids.Distinct().Count());
        vectors.BatchSizes.Clear(); vectors.PointIds.Clear();
        await pipeline.IndexAsync(document, _ => Task.CompletedTask, default);
        Assert.Equal(ids, vectors.PointIds);
    }

    [Fact]
    public async Task IncorrectEmbeddingDimensionFailsBeforeWritingToQdrant()
    {
        using var vectors = new Vectors(); using var model = new ConversationContextTests.Model();
        var options = Options() with { Vector = new("provenance-test", 3) };
        var error = await Assert.ThrowsAsync<doc_reader.Application.Exceptions.DocumentIndexException>(() =>
            new RagPipeline(TestInferenceLimits.WithIndexing(options), model, vectors.Client).IndexAsync(Document(), _ => Task.CompletedTask, default));
        Assert.Equal(ProcessingFailure.EmbeddingUnavailable, error.Failure);
        Assert.Null(vectors.LastUpsert);
    }

    [Fact]
    public async Task UnavailableQdrantProducesSafeIndexFailure()
    {
        using var vectors = new Vectors { FailUpsert = true }; using var model = new ConversationContextTests.Model();
        var error = await Assert.ThrowsAsync<doc_reader.Application.Exceptions.DocumentIndexException>(() =>
            new RagPipeline(TestInferenceLimits.WithIndexing(Options()), model, vectors.Client).IndexAsync(Document(), _ => Task.CompletedTask, default));
        Assert.Equal(ProcessingFailure.IndexUnavailable, error.Failure);
    }

    [Fact]
    public async Task FailedObsoletePointCleanupFailsIndexingAndCanBeRetried()
    {
        using var vectors = new Vectors { FailDelete = true }; using var model = new ConversationContextTests.Model();
        var pipeline = new RagPipeline(TestInferenceLimits.WithIndexing(Options()), model, vectors.Client);
        var document = Document();
        var error = await Assert.ThrowsAsync<doc_reader.Application.Exceptions.DocumentIndexException>(() =>
            pipeline.IndexAsync(document, _ => Task.CompletedTask, default));
        Assert.Equal(ProcessingFailure.IndexUnavailable, error.Failure);
        var originalId = Assert.Single(vectors.LastUpsert!.Points).Id.Uuid;
        vectors.FailDelete = false;
        Assert.Equal(1, await pipeline.IndexAsync(document, _ => Task.CompletedTask, default));
        Assert.Equal(originalId, Assert.Single(vectors.LastUpsert!.Points).Id.Uuid);
    }

    [Theory]
    [InlineData(3, Distance.Cosine)]
    [InlineData(4, Distance.Euclid)]
    public async Task IncompatibleCollectionIsRejectedBeforeEmbeddingOrUpsert(int size, Distance distance)
    {
        using var vectors = new Vectors(existing: true) { CollectionOverride = new VectorParams { Size = (ulong)size, Distance = distance } };
        using var model = new ConversationContextTests.Model();
        var error = await Assert.ThrowsAsync<doc_reader.Application.Exceptions.DocumentIndexException>(() =>
            new RagPipeline(TestInferenceLimits.WithIndexing(Options()), model, vectors.Client).IndexAsync(Document(), _ => Task.CompletedTask, default));
        Assert.Equal(ProcessingFailure.IndexUnavailable, error.Failure);
        Assert.Equal(0, model.EmbedCalls);
        Assert.Null(vectors.LastUpsert);
    }

    [Fact]
    public async Task PdfExtractionAndFileLibraryKeepPagesAndCatalogCompatibleFragmentIds()
    {
        var directory = Directory.CreateTempSubdirectory("geo-ai-provenance-");
        try
        {
            var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
            var font = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
            builder.AddPage(200, 200).AddText("FIRST", 12, new UglyToad.PdfPig.Core.PdfPoint(20, 100), font);
            builder.AddPage(200, 200).AddText("SECOND", 12, new UglyToad.PdfPig.Core.PdfPoint(20, 100), font);
            await File.WriteAllBytesAsync(Path.Combine(directory.FullName, "source.pdf"), builder.Build());
            var options = Options() with { Storage = new(directory.FullName, directory.FullName) };
            var reader = new DocumentContentReader(options, settings: TestDocumentLimits.Settings);
            var snapshot = await reader.ReadAsync("source.pdf", default);
            var row = new DocumentEntity { RelativePath = "source.pdf" }; snapshot.ApplyTo(row);
            // Existing catalog IDs are authoritative even if older data used a different generator.
            foreach (var fragment in row.Fragments) fragment.Id = Guid.NewGuid();
            var document = Assert.Single(await new FileDocumentLibrary(new Catalog(row), reader, new User()).LoadAsync(default));
            Assert.Equal(new int?[] { 1, 2 }, document.Fragments!.Select(fragment => fragment.Page));
            Assert.Equal(row.Fragments.Select(fragment => fragment.Id), document.Fragments!.Select(fragment => fragment.FragmentId!.Value));
            Assert.All(document.Fragments!, fragment => Assert.Null(fragment.Section));
            Assert.Equal(row.ExtractionKey, document.ExtractionKey);
            Assert.Equal(row.ModifiedAtUtc, document.ModifiedAtUtc);
        }
        finally { directory.Delete(recursive: true); }
    }

    private sealed class User : ICurrentUser { public Guid UserId { get; } = Guid.NewGuid(); public Guid SessionId => Guid.Empty; }
    private sealed class Catalog(DocumentEntity row) : EmptyDocumentCatalogStore
    {
        public override Task<IReadOnlyList<DocumentEntity>> ReadableAsync(Guid userId, CancellationToken token) => Task.FromResult<IReadOnlyList<DocumentEntity>>([row]);
        public override Task ValidateAsync(Guid userId, IReadOnlyList<SourceDocument> documents, CancellationToken token) => Task.CompletedTask;
        public override Task<IReadOnlyList<DocumentFragment>> ReadFragmentsAsync(Guid userId, Guid documentId, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<DocumentFragment>>(row.Fragments.OrderBy(fragment => fragment.Ordinal).ToArray());
    }
    private sealed class Scope : IDocumentScopeValidator { public Task ValidateAsync(IReadOnlyList<SourceDocument> documents, CancellationToken token) => Task.CompletedTask; }
    private sealed class Vectors : CallInvoker, IDisposable
    {
        internal ConcurrentGenerationTests.VectorInvoker Inner { get; }
        internal QdrantClient Client { get; }
        internal UpsertPoints? LastUpsert;
        internal bool FailUpsert, FailDelete;
        internal ulong? CountOverride;
        internal VectorParams? CollectionOverride;
        internal List<int> BatchSizes { get; } = [];
        internal List<string> PointIds { get; } = [];
        internal Vectors(bool existing = false)
        {
            Inner = new(existing ? new VectorParams { Size = 4, Distance = Distance.Cosine } : null);
            Client = new(new QdrantGrpcClient(this));
        }
        public void Dispose() => Client.Dispose();
        public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request)
        {
            if (request is CountPoints && CountOverride.HasValue)
            {
                object response = new CountResponse { Result = new CountResult { Count = CountOverride.Value } };
                return new(Task.FromResult((TResponse)response), Task.FromResult(new Metadata()), () => Status.DefaultSuccess, () => new Metadata(), () => { });
            }
            if (request is GetCollectionInfoRequest && CollectionOverride is not null)
            {
                object response = new GetCollectionInfoResponse
                {
                    Result = new CollectionInfo
                    {
                        Config = new CollectionConfig
                        { Params = new CollectionParams { VectorsConfig = new VectorsConfig { Params = CollectionOverride } } }
                    }
                };
                return new(Task.FromResult((TResponse)response), Task.FromResult(new Metadata()), () => Status.DefaultSuccess, () => new Metadata(), () => { });
            }
            if (request is DeletePoints && FailDelete) throw new RpcException(new Status(StatusCode.Unavailable, "unavailable"));
            if (request is UpsertPoints points)
            {
                if (FailUpsert) throw new RpcException(new Status(StatusCode.Unavailable, "unavailable"));
                LastUpsert = points;
                BatchSizes.Add(points.Points.Count);
                PointIds.AddRange(points.Points.Select(point => point.Id.Uuid));
            }
            return Inner.AsyncUnaryCall(method, host, options, request);
        }
        public override TResponse BlockingUnaryCall<TRequest, TResponse>(Method<TRequest, TResponse> m, string? h, CallOptions o, TRequest r) => throw new NotSupportedException();
        public override AsyncServerStreamingCall<TResponse> AsyncServerStreamingCall<TRequest, TResponse>(Method<TRequest, TResponse> m, string? h, CallOptions o, TRequest r) => throw new NotSupportedException();
        public override AsyncClientStreamingCall<TRequest, TResponse> AsyncClientStreamingCall<TRequest, TResponse>(Method<TRequest, TResponse> m, string? h, CallOptions o) => throw new NotSupportedException();
        public override AsyncDuplexStreamingCall<TRequest, TResponse> AsyncDuplexStreamingCall<TRequest, TResponse>(Method<TRequest, TResponse> m, string? h, CallOptions o) => throw new NotSupportedException();
    }
}
