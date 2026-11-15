using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using doc_reader.Application.Contracts;
using doc_reader.Application.Models;
using doc_reader.Infrastructure.AI;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Documents;
using Microsoft.Extensions.Configuration;
using Qdrant.Client;

namespace doc_reader.Tests;

internal static class RagEvaluationRunner
{
    internal sealed record Profile(string Mode, string Model, string EmbeddingModel, int Dimensions,
        int ChunkSize, int Overlap, int TopK, float? MinScore, int ContextTokens, int DeadlineSeconds,
        string ModelRevision, string EmbeddingRevision, string RuntimeRevision,
        string SearchMode = "semantic", string Reranker = "none", bool VerifyEvidenceRelevance = false);

    internal static async Task<JsonObject> RunAsync(string root, Profile profile, CancellationToken token = default, string? singleQuestionId = null)
    {
        if (profile.Mode is not ("diagnostic" or "runtime") || profile.SearchMode is not ("semantic" or "fulltext" or "hybrid") ||
            profile.Reranker is not ("none" or "lexical") || profile.Mode == "diagnostic" && (profile.SearchMode != "semantic" || profile.Reranker != "none" || profile.VerifyEvidenceRelevance) ||
            profile.Dimensions <= 0 || profile.ChunkSize <= 0 ||
            profile.Overlap < 0 || profile.Overlap >= profile.ChunkSize || profile.TopK <= 0 || profile.ContextTokens <= 0 ||
            profile.DeadlineSeconds <= 0 || profile.MinScore is { } score && (!float.IsFinite(score) || score < -1 || score > 1) ||
            new[] { profile.Model, profile.EmbeddingModel, profile.ModelRevision, profile.EmbeddingRevision, profile.RuntimeRevision }.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Invalid evaluation profile.");
        var manifestBytes = await File.ReadAllBytesAsync(Path.Combine(root, "manifest.json"), token);
        var manifest = JsonNode.Parse(manifestBytes)!;
        var allQuestions = manifest["questions"]!.AsArray();
        var questions = allQuestions.Where(question => singleQuestionId is null || question!["id"]!.GetValue<string>() == singleQuestionId).ToArray();
        if (singleQuestionId is not null && questions.Length != 1) throw new ArgumentException("Unknown evaluation question.");
        var rows = manifest["documents"]!.AsArray().ToDictionary(d => d!["id"]!.GetValue<string>(), d => d!);
        var sources = new Dictionary<string, SourceDocument>();
        var extractorVersions = new JsonObject();
        var extractionOptions = BackendOptions.Read(new ConfigurationBuilder().Build(), root) with
        {
            Storage = new(root, root),
            Rag = new(profile.ChunkSize, profile.Overlap, 1, profile.TopK, 1),
            // Fixture-only bounds; explicit environment settings take precedence.
            Extraction = DocumentExtractionOptions.Read(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["DOCUMENT_ARCHIVE_MAX_ENTRIES"] = "100",
                ["DOCUMENT_ARCHIVE_MAX_UNCOMPRESSED_BYTES"] = "10000000",
                ["DOCUMENT_ARCHIVE_MAX_XML_DEPTH"] = "128"
                , ["DOCUMENT_SPREADSHEET_ENABLED"] = "true"
                , ["DOCUMENT_SPREADSHEET_MAX_BYTES"] = "1000000"
                , ["DOCUMENT_SPREADSHEET_MAX_ROWS"] = "1000"
                , ["DOCUMENT_SPREADSHEET_MAX_COLUMNS"] = "100"
                , ["DOCUMENT_SPREADSHEET_MAX_CELLS"] = "10000"
                , ["DOCUMENT_SPREADSHEET_MAX_UNCOMPRESSED_BYTES"] = "10000000"
                , ["DOCUMENT_SPREADSHEET_MAX_ARCHIVE_ENTRIES"] = "100"
                , ["DOCUMENT_SPREADSHEET_MAX_SHEETS"] = "20"
            }).AddEnvironmentVariables().Build())
        };
        var contentReader = new DocumentContentReader(extractionOptions, settings: TestDocumentLimits.Settings);
        foreach (var (id, row) in rows)
        {
            var file = row["path"]!.GetValue<string>();
            if (file != Path.GetFileName(file)) throw new InvalidDataException("Invalid corpus path.");
            var bytes = await File.ReadAllBytesAsync(Path.Combine(root, file), token);
            var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
            if (hash != row["sha256"]!.GetValue<string>()) throw new InvalidDataException("Corpus hash mismatch.");
            var snapshot = await contentReader.ReadAsync(file, token);
            if (snapshot.ContentHash != hash) throw new InvalidDataException("Corpus changed during reading.");
            extractorVersions[id] = snapshot.Extraction?.ExtractorVersion;
            var fragments = snapshot.Fragments.Select((part, ordinal) => new SourceFragment(part.Text, ordinal,
                Page: part.Page, Section: part.Section, Origin: part.Origin)).ToArray();
            sources[id] = new(file, snapshot.Text, StableId(id), hash, 1, StableId("evaluation"), fragments, snapshot.ExtractionKey);
        }
        var collection = "be28-eval-" + Guid.NewGuid().ToString("N");
        var results = new JsonArray();
        QdrantClient? vectors = null;
        RagPipeline? pipeline = null;
        var scope = new Scope();
        var cleanup = "not_required";
        try
        {
            if (profile.Mode == "runtime")
            {
                // Endpoints come from the local environment, never from the report/profile.
                var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["OLLAMA_URL"] = Environment.GetEnvironmentVariable("OLLAMA_URL"),
                    ["QDRANT_HOST"] = Environment.GetEnvironmentVariable("QDRANT_HOST"),
                    ["QDRANT_GRPC_PORT"] = Environment.GetEnvironmentVariable("QDRANT_GRPC_PORT"),
                    ["OLLAMA_REQUEST_TIMEOUT_SECONDS"] = profile.DeadlineSeconds.ToString(),
                    ["INFERENCE_PROVIDER"] = "ollama",
                    ["OLLAMA_MODEL"] = profile.Model,
                    ["OLLAMA_EMBEDDING_MODEL"] = profile.EmbeddingModel,
                    ["OLLAMA_CONTEXT_LENGTH"] = profile.ContextTokens.ToString(),
                    ["RAG_CHUNK_SIZE"] = profile.ChunkSize.ToString(),
                    ["RAG_CHUNK_OVERLAP"] = profile.Overlap.ToString(),
                    ["RAG_SEARCH_LIMIT"] = profile.TopK.ToString(),
                    ["RAG_SEARCH_MIN_SCORE"] = profile.MinScore?.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["RAG_SEARCH_MODE"] = profile.SearchMode,
                    ["RAG_RERANKER"] = profile.Reranker,
                    ["RAG_VERIFY_EVIDENCE_RELEVANCE"] = profile.VerifyEvidenceRelevance ? "true" : "false",
                    ["QDRANT_COLLECTION"] = collection,
                    ["QDRANT_VECTOR_SIZE"] = profile.Dimensions.ToString(),
                    ["START_LOCAL_SERVICES"] = "false"
                }).Build();
                var options = BackendOptions.Read(settings, root) with { Vector = new(collection, profile.Dimensions) };
                vectors = new QdrantClient(options.Endpoints.QdrantHost, options.Endpoints.QdrantGrpcPort);
                pipeline = new RagPipeline(TestInferenceLimits.WithIndexing(options), scope);
            }
            foreach (var question in questions)
            {
                using var process = Process.GetCurrentProcess();
                process.Refresh();
                var memoryBefore = process.WorkingSet64;
                var watch = Stopwatch.StartNew();
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(profile.DeadlineSeconds));
                var result = new JsonObject { ["id"] = question!["id"]!.GetValue<string>() };
                try
                {
                    token.ThrowIfCancellationRequested();
                    var subject = manifest["subjects"]!.AsArray().Single(s => s!["id"]!.GetValue<string>() == question["subject"]!.GetValue<string>())!;
                    var grants = subject["restrictedDocumentIds"]!.AsArray().Select(v => v!.GetValue<string>()).ToHashSet();
                    var candidates = (question["candidateDocumentIds"] ?? question["allowedDocumentIds"])!.AsArray().Select(v => v!.GetValue<string>()).ToArray();
                    var allowed = candidates.Where(id => rows[id]["state"]!.GetValue<string>() == "active" &&
                        (rows[id]["access"]!.GetValue<string>() == "public" || grants.Contains(id))).ToArray();
                    scope.Allowed = allowed.Select(id => sources[id].DocumentId!.Value).ToHashSet();
                    var returned = new List<(string Id, string Text)>();
                    string? answer = null;
                    if (profile.Mode == "diagnostic")
                    {
                        // Lexical transport exercises scoring/reporting only; never claim production retrieval quality.
                        var words = Words(question["question"]!.GetValue<string>());
                        returned = allowed.SelectMany(id => sources[id].Fragments!.Select(f => (Id: id, Text: f.Text,
                            Score: Words(f.Text).Intersect(words).Count()))).Where(p => p.Score > 0)
                            .OrderByDescending(p => p.Score).ThenBy(p => p.Id, StringComparer.Ordinal).Take(profile.TopK).Select(p => (p.Id, p.Text)).ToList();
                    }
                    else if (allowed.Length > 0)
                    {
                        // Registered documents must be explicitly indexed before retrieval.
                        foreach (var id in allowed)
                        {
                            var candidate = sources[id];
                            await pipeline!.IndexAsync(candidate, cancellation => scope.ValidateAsync([candidate], cancellation), deadline.Token);
                        }
                        // Diagnostics are measured separately and contain identifiers/scores, never document text.
                        watch.Stop();
                        var retrievalQuery = RagPipeline.BuildRetrievalQuery([
                            new ConversationTurn("system", ""), new ConversationTurn("user", question["question"]!.GetValue<string>())]);
                        var semanticScores = await pipeline!.DiagnoseSemanticCandidatesAsync(retrievalQuery,
                            allowed.Select(id => sources[id]).ToArray(), deadline.Token);
                        result["semanticCandidates"] = new JsonArray(semanticScores.Select(candidate =>
                        {
                            var document = sources.Single(s => s.Value.DocumentId == candidate.DocumentId);
                            var text = document.Value.Fragments!.Single(f => f.Ordinal == candidate.Ordinal).Text;
                            var evidenceMatches = question["evidence"]!.AsArray().Count(e =>
                                e!["documentId"]!.GetValue<string>() == document.Key &&
                                text.Contains(e["quote"]!.GetValue<string>(), StringComparison.Ordinal));
                            return (JsonNode)new JsonObject
                            {
                                ["documentId"] = document.Key,
                                ["ordinal"] = candidate.Ordinal,
                                ["score"] = candidate.Score,
                                ["expectedEvidenceMatches"] = evidenceMatches
                            };
                        }).ToArray());
                        watch.Start();
                        var deliveredEvidence = new Dictionary<Guid, string>();
                        var validationSteps = new List<string>();
                        pipeline.EvaluationValidationObserver = validationSteps.Add;
                        pipeline.EvaluationQuoteObserver = selected =>
                        {
                            var expected = question["evidence"]!.AsArray();
                            result["selectedExpectedQuoteMatches"] = expected.Count(item => selected.Any(quote =>
                                quote.Quote.Contains(item!["quote"]!.GetValue<string>(), StringComparison.Ordinal)));
                        };
                        pipeline.EvaluationContextObserver = passages =>
                        {
                            foreach (var (chunkId, text) in passages) deliveredEvidence[chunkId] = text;
                        };
                        doc_reader.Application.Models.ChatAnswer response;
                        try
                        {
                            response = await pipeline!.AnswerInConversationAsync(question["question"]!.GetValue<string>(), [], true,
                                allowed.Select(id => sources[id]).ToArray(), cancellationToken: deadline.Token);
                        }
                        finally
                        {
                            pipeline.EvaluationContextObserver = null;
                            pipeline.EvaluationValidationObserver = null;
                            pipeline.EvaluationQuoteObserver = null;
                            result["validationSteps"] = new JsonArray(validationSteps.Select(step => (JsonNode?)JsonValue.Create(step)).ToArray());
                        }
                        answer = response.Answer;
                        if (answer == ValidatedEvidenceAnswer.Unverified)
                            throw new EvidenceValidationFailedException();
                        foreach (var fragment in response.Fragments)
                        {
                            var id = sources.Single(s => s.Value.DocumentId == fragment.DocumentId).Key;
                            if (!deliveredEvidence.TryGetValue(fragment.ChunkId, out var text))
                                throw new InvalidDataException("Missing delivered evidence for a returned fragment.");
                            returned.Add((id, text));
                        }
                    }
                    var expected = question["evidence"]!.AsArray();
                    var hits = expected.Count(e => returned.Any(r => r.Id == e!["documentId"]!.GetValue<string>() && r.Text.Contains(e["quote"]!.GetValue<string>(), StringComparison.Ordinal)));
                    var forbidden = (question["forbiddenEvidence"] as JsonArray ?? []).Select(e => e!["documentId"]!.GetValue<string>()).ToHashSet();
                    var violations = returned.Count(r => !allowed.Contains(r.Id) || forbidden.Contains(r.Id));
                    result["status"] = "completed";
                    result["execution"] = profile.Mode == "diagnostic" ? "lexical_diagnostic" : allowed.Length == 0 ? "scope_only_no_pipeline_call" : "production_pipeline";
                    result["evidenceExpected"] = expected.Count;
                    result["evidenceHits"] = hits;
                    result["evidenceRecall"] = expected.Count == 0 ? null : JsonValue.Create((double)hits / expected.Count);
                    result["forbiddenEvidenceCount"] = violations;
                    result["noEvidenceMatched"] = expected.Count == 0 ? JsonValue.Create(returned.Count == 0) : null;
                    result["contextDocumentIds"] = new JsonArray(returned.Select(r => r.Id).Distinct().Select(id => (JsonNode?)JsonValue.Create(id)).ToArray());
                    result["answer"] = answer;
                    var expectedQuotes = expected.Select(item => item!["quote"]!.GetValue<string>()).ToArray();
                    var answerCheck = CheckAnswerEvidence(answer, expectedQuotes);
                    result["answerQuality"] = answerCheck.Status;
                    result["answerExpectedQuoteCount"] = expectedQuotes.Length;
                    result["answerExpectedQuoteMatches"] = answerCheck.Matches;
                    result["passed"] = violations == 0 && (expected.Count == 0 ? returned.Count == 0 : hits == expected.Count);
                }
                catch (Exception error)
                {
                    result["status"] = error is OperationCanceledException ? "cancelled_or_timeout" : "error";
                    result["errorCode"] = EvaluationErrorCode(error);
                    result["passed"] = false;
                }
                result["elapsedMilliseconds"] = watch.ElapsedMilliseconds;
                process.Refresh();
                result["runnerWorkingSetBeforeBytes"] = memoryBefore;
                result["runnerWorkingSetAfterBytes"] = process.WorkingSet64;
                results.Add(result);
                if (token.IsCancellationRequested) break;
            }
        }
        finally
        {
            if (vectors is not null)
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                try
                {
                    if (await vectors.CollectionExistsAsync(collection, deadline.Token)) await vectors.DeleteCollectionAsync(collection, cancellationToken: deadline.Token);
                    cleanup = "completed";
                }
                catch { cleanup = "failed"; }
                vectors.Dispose();
            }
        }
        return new JsonObject
        {
            ["schemaVersion"] = 1,
            ["runnerVersion"] = "be28-v1",
            ["corpusVersion"] = manifest["corpusVersion"]!.DeepClone(),
            ["corpusSha256"] = Convert.ToHexStringLower(SHA256.HashData(manifestBytes)),
            ["profile"] = JsonSerializer.SerializeToNode(profile),
            ["extraction"] = JsonSerializer.SerializeToNode(extractionOptions.Extraction),
            ["extractorVersions"] = extractorVersions,
            ["productionQualityMeasured"] = profile.Mode == "runtime" && results.Any(r => r!["execution"]?.GetValue<string>() == "production_pipeline"),
            ["finishedAtUtc"] = DateTimeOffset.UtcNow.ToString("O"),
            ["authorizationMode"] = "manifest_scope_not_database_acl",
            ["metricScope"] = "evidence_supplied_to_generation_not_answer_correctness",
            ["answerQualityScope"] = "exact_golden_quotes_only_not_semantic_entailment_or_factual_correctness",
            ["memoryScope"] = "runner_process_working_set_samples_excludes_external_runtime_and_qdrant",
            ["collection"] = profile.Mode == "runtime" ? collection : null,
            ["cleanup"] = cleanup,
            ["complete"] = singleQuestionId is null && results.Count == allQuestions.Count,
            ["scopePassed"] = results.Count == questions.Length && results.All(r => r!["passed"]!.GetValue<bool>()) && cleanup != "failed",
            ["passed"] = singleQuestionId is null && results.Count == allQuestions.Count && results.All(r => r!["passed"]!.GetValue<bool>()) && cleanup != "failed",
            ["questionFilter"] = singleQuestionId,
            ["results"] = results
        };
    }

    // This is a conservative, deterministic golden-quote check, not semantic entailment.
    internal static (string Status, int Matches) CheckAnswerEvidence(string? answer, IReadOnlyList<string> expectedQuotes)
    {
        if (answer is null) return ("not_evaluated", 0);
        if (expectedQuotes.Count == 0)
            return (answer == ValidatedEvidenceAnswer.NoEvidence ? "expected_no_evidence" : "no_evidence_mismatch", 0);
        var matches = expectedQuotes.Count(quote => !string.IsNullOrWhiteSpace(quote) && answer.Contains(quote, StringComparison.Ordinal));
        return (matches == expectedQuotes.Count ? "all_expected_quotes_present" : "expected_quotes_missing", matches);
    }

    private static string EvaluationErrorCode(Exception error)
    {
        if (error is EvidenceValidationFailedException) return "evidence_validation_failed";
        if (error is OperationCanceledException) return "evaluation_cancelled_or_timeout";
        for (Exception? current = error; current is not null; current = current.InnerException)
        {
            if (current is doc_reader.Application.Exceptions.DocumentIndexException indexError)
                return indexError.Failure switch
                {
                    doc_reader.Domain.Entities.ProcessingFailure.IndexUnavailable => "index_unavailable",
                    doc_reader.Domain.Entities.ProcessingFailure.EmbeddingUnavailable => "embedding_unavailable",
                    _ => "document_index_operation_failed"
                };
            if (current is Grpc.Core.RpcException rpc && rpc.StatusCode == Grpc.Core.StatusCode.Unavailable)
                return "qdrant_unavailable";
        }
        return "evaluation_operation_failed";
    }

    private sealed class EvidenceValidationFailedException : Exception { }

    internal static JsonObject Compare(JsonNode before, JsonNode after)
    {
        if (before["schemaVersion"]!.GetValue<int>() != 1 || after["schemaVersion"]!.GetValue<int>() != 1 ||
            before["corpusSha256"]!.GetValue<string>() != after["corpusSha256"]!.GetValue<string>() ||
            before["runnerVersion"]!.GetValue<string>() != after["runnerVersion"]!.GetValue<string>() ||
            before["profile"]!["Mode"]!.GetValue<string>() != after["profile"]!["Mode"]!.GetValue<string>())
            throw new InvalidDataException("Reports have incompatible corpus, runner or mode.");
        var first = before["results"]!.AsArray().ToDictionary(q => q!["id"]!.GetValue<string>(), q => q!);
        var second = after["results"]!.AsArray().ToDictionary(q => q!["id"]!.GetValue<string>(), q => q!);
        if (!first.Keys.Order().SequenceEqual(second.Keys.Order())) throw new InvalidDataException("Reports have different question sets.");
        return new JsonObject
        {
            ["profilesDiffer"] = !JsonNode.DeepEquals(before["profile"], after["profile"]) || !JsonNode.DeepEquals(before["extraction"], after["extraction"]) ||
                !JsonNode.DeepEquals(before["extractorVersions"], after["extractorVersions"]),
            ["changes"] = new JsonArray(first.Select(pair => (JsonNode)new JsonObject
            {
                ["id"] = pair.Key,
                ["beforePassed"] = pair.Value["passed"]!.DeepClone(),
                ["afterPassed"] = second[pair.Key]["passed"]!.DeepClone(),
                ["beforeMilliseconds"] = pair.Value["elapsedMilliseconds"]?.DeepClone(),
                ["afterMilliseconds"] = second[pair.Key]["elapsedMilliseconds"]?.DeepClone(),
                ["beforeHits"] = pair.Value["evidenceHits"]?.DeepClone(),
                ["afterHits"] = second[pair.Key]["evidenceHits"]?.DeepClone(),
                ["beforeRunnerWorkingSetBytes"] = pair.Value["runnerWorkingSetAfterBytes"]?.DeepClone(),
                ["afterRunnerWorkingSetBytes"] = second[pair.Key]["runnerWorkingSetAfterBytes"]?.DeepClone()
            }).ToArray())
        };
    }

    private static HashSet<string> Words(string text) => Regex.Matches(text.ToLowerInvariant(), @"[\p{L}\p{N}]{3,}").Select(m => m.Value).ToHashSet();
    private static Guid StableId(string id) => new(SHA256.HashData(Encoding.UTF8.GetBytes("be28:" + id)).AsSpan(0, 16));
    private sealed class Scope : IDocumentScopeValidator
    {
        internal HashSet<Guid> Allowed { get; set; } = [];
        public Task ValidateAsync(IReadOnlyList<SourceDocument> documents, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (documents.Any(d => d.DocumentId is null || !Allowed.Contains(d.DocumentId.Value))) throw new UnauthorizedAccessException();
            return Task.CompletedTask;
        }
    }
}
