using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace doc_reader.Tests;

public sealed class RagEvaluationRunnerTests
{
    private static readonly RagEvaluationRunner.Profile Diagnostic = new("diagnostic", "not-used", "not-used", 4, 512, 64, 5, null, 4096, 30, "unverified", "unverified", "unverified");
    private static string Root => Path.Combine(AppContext.BaseDirectory, "Fixtures", "RAG");

    [Fact]
    public void AnswerEvidenceCheckDistinguishesMissingQuotesAndNoAnswer()
    {
        Assert.Equal(("all_expected_quotes_present", 2), RagEvaluationRunner.CheckAnswerEvidence("Руда: 2 г/т; интервал 10–20 м", ["2 г/т", "10–20 м"]));
        Assert.Equal(("expected_quotes_missing", 1), RagEvaluationRunner.CheckAnswerEvidence("Руда: 2 г/т", ["2 г/т", "10–20 м"]));
        Assert.Equal(("no_evidence_mismatch", 0), RagEvaluationRunner.CheckAnswerEvidence("Выдуманный факт", []));
        Assert.Equal(("expected_no_evidence", 0), RagEvaluationRunner.CheckAnswerEvidence(doc_reader.Infrastructure.AI.ValidatedEvidenceAnswer.NoEvidence, []));
        Assert.Equal(("not_evaluated", 0), RagEvaluationRunner.CheckAnswerEvidence(null, ["факт"]));
    }

    [Fact]
    public async Task ReportsAreRepeatableAndComparisonRecordsProfileChanges()
    {
        var first = await RagEvaluationRunner.RunAsync(Root, Diagnostic);
        var repeat = await RagEvaluationRunner.RunAsync(Root, Diagnostic);
        Assert.True(first["complete"]!.GetValue<bool>());
        Assert.False(first["productionQualityMeasured"]!.GetValue<bool>());
        Assert.Equal(12, first["results"]!.AsArray().Count);
        foreach (var result in first["results"]!.AsArray())
        { result!.AsObject().Remove("elapsedMilliseconds"); result.AsObject().Remove("runnerWorkingSetBeforeBytes"); result.AsObject().Remove("runnerWorkingSetAfterBytes"); }
        foreach (var result in repeat["results"]!.AsArray())
        { result!.AsObject().Remove("elapsedMilliseconds"); result.AsObject().Remove("runnerWorkingSetBeforeBytes"); result.AsObject().Remove("runnerWorkingSetAfterBytes"); }
        first.Remove("finishedAtUtc"); repeat.Remove("finishedAtUtc");
        Assert.True(JsonNode.DeepEquals(first, repeat));
        var changed = await RagEvaluationRunner.RunAsync(Root, Diagnostic with { TopK = 1 });
        var comparison = RagEvaluationRunner.Compare(first, changed);
        Assert.True(comparison["profilesDiffer"]!.GetValue<bool>());
        Assert.Equal(12, comparison["changes"]!.AsArray().Count);
        changed["corpusSha256"] = "different";
        Assert.Throws<InvalidDataException>(() => RagEvaluationRunner.Compare(first, changed));
    }

    [Fact]
    public async Task PreCancelledAndInvalidProfilesDoNotStartEvaluation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        // Cancellation during execution is terminal; cancellation before input reading throws normally.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RagEvaluationRunner.RunAsync(Root, Diagnostic, cancellation.Token));
        await Assert.ThrowsAsync<ArgumentException>(() => RagEvaluationRunner.RunAsync(Root, Diagnostic with { TopK = 0 }));
    }

    [Fact]
    public async Task ScopedRunCannotBeMistakenForFullAcceptance()
    {
        var report = await RagEvaluationRunner.RunAsync(Root, Diagnostic, singleQuestionId: "q-scenario-versions");
        Assert.Single(report["results"]!.AsArray());
        Assert.False(report["complete"]!.GetValue<bool>());
        Assert.False(report["passed"]!.GetValue<bool>());
        Assert.Equal("q-scenario-versions", report["questionFilter"]!.GetValue<string>());
        await Assert.ThrowsAsync<ArgumentException>(() => RagEvaluationRunner.RunAsync(Root, Diagnostic, singleQuestionId: "missing"));
    }

    [Fact]
    public async Task ExplicitEvaluationEntryPoint()
    {
        var profilePath = Environment.GetEnvironmentVariable("GEO_AI_RAG_EVALUATION_PROFILE");
        if (string.IsNullOrWhiteSpace(profilePath)) return; // Ordinary CI never starts inference.
        var reportPath = Environment.GetEnvironmentVariable("GEO_AI_RAG_EVALUATION_REPORT") ?? throw new ArgumentException("Report path required.");
        var profile = JsonSerializer.Deserialize<RagEvaluationRunner.Profile>(await File.ReadAllTextAsync(profilePath))!;
        if (profile.Mode == "runtime" && Environment.GetEnvironmentVariable("GEO_AI_ALLOW_RUNTIME_EVALUATION") != "1")
            throw new InvalidOperationException("Runtime evaluation requires explicit opt-in.");
        var questionId = Environment.GetEnvironmentVariable("GEO_AI_RAG_EVALUATION_QUESTION");
        var report = await RagEvaluationRunner.RunAsync(Root, profile, singleQuestionId: string.IsNullOrWhiteSpace(questionId) ? null : questionId);
        var directory = Path.GetDirectoryName(Path.GetFullPath(reportPath))!;
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(reportPath, report.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        var previous = Environment.GetEnvironmentVariable("GEO_AI_RAG_EVALUATION_PREVIOUS");
        if (!string.IsNullOrWhiteSpace(previous))
            await File.WriteAllTextAsync(reportPath + ".comparison.json", RagEvaluationRunner.Compare(JsonNode.Parse(await File.ReadAllTextAsync(previous))!, report)
                .ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        Assert.True(report[string.IsNullOrWhiteSpace(questionId) ? "passed" : "scopePassed"]!.GetValue<bool>(), "Evaluation failed; inspect the written report.");
    }
}
