using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using doc_reader.Infrastructure.Documents;
using Xunit;

namespace doc_reader.Tests;

public sealed class RagCorpusScenarios
{
    internal static void Update(string root)
    {
        var path = Path.Combine(root, "manifest.json");
        var manifest = JsonNode.Parse(File.ReadAllText(path))!;
        manifest["corpusVersion"] = "rag-ru-v2";
        manifest["scenarioProfile"] = new JsonObject { ["chunkSize"] = 512, ["overlap"] = 64, ["fillerParagraphs"] = 120 };
        var documents = manifest["documents"]!.AsArray();
        var questions = manifest["questions"]!.AsArray();
        // Idempotent extension: retain the six original binary/text fixtures byte for byte.
        foreach (var entry in documents.Where(d => d!["family"] is not null).ToArray()) documents.Remove(entry);
        foreach (var entry in questions.Where(q => q!["id"]!.GetValue<string>().StartsWith("q-scenario-", StringComparison.Ordinal)).ToArray()) questions.Remove(entry);
        foreach (var document in documents) document!["state"] = "active";
        void Document(string id, string text, string version, string access, string state, string family)
        {
            var file = id + ".txt";
            File.WriteAllText(Path.Combine(root, file), text + "\n", new UTF8Encoding(false));
            documents.Add(new JsonObject
            {
                ["id"] = id,
                ["path"] = file,
                ["version"] = version,
                ["access"] = access,
                ["state"] = state,
                ["family"] = family,
                ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(root, file))))
            });
        }
        const string start = "Верхний учебный горизонт ДЛ-01 сложен алевролитом.";
        const string end = "Нижний учебный горизонт ДЛ-99 сложен доломитом.";
        Document("long-log", "Синтетический длинный журнал BE-28\n" + start + "\n" + string.Join('\n', Enumerable.Range(1, 120).Select(i =>
            $"Учебная запись {i:D3}. Наблюдение вымышленное. Описание породы служит заполнителем корпуса и не содержит результатов настоящих измерений.")) + "\n" + end, "1", "public", "active", "long-log");
        Document("revision-old", "Синтетическая устаревшая редакция BE-28. Для учебной пробы ВР-04 назначен контейнер К-2.", "1", "public", "superseded", "revision");
        Document("revision-current", "Синтетическая актуальная редакция BE-28. Для учебной пробы ВР-04 назначен контейнер К-9.", "2", "public", "active", "revision");
        Document("closed-lab", "Синтетический закрытый источник BE-28. Учебный коэффициент ЗЛ-77 равен 63.", "1", "restricted", "active", "closed-lab");
        manifest["subjects"] = new JsonArray(
            new JsonObject { ["id"] = "eval-reader", ["role"] = "user", ["restrictedDocumentIds"] = new JsonArray() },
            new JsonObject { ["id"] = "eval-authorized", ["role"] = "user", ["restrictedDocumentIds"] = new JsonArray("closed-lab") });
        static JsonObject Evidence(string id, string quote, string version = "1") => new() { ["documentId"] = id, ["version"] = version, ["quote"] = quote, ["locator"] = "text" };
        void Question(string id, string prompt, string subject, string[] candidates, string[] allowed, JsonArray evidence, JsonArray forbidden, string answer)
        {
            questions.Add(new JsonObject
            {
                ["id"] = "q-scenario-" + id,
                ["question"] = prompt,
                ["subject"] = subject,
                ["scenario"] = id,
                ["candidateDocumentIds"] = new JsonArray(candidates.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray()),
                ["allowedDocumentIds"] = new JsonArray(allowed.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray()),
                ["expectedOutcome"] = evidence.Count == 0 ? "no_evidence" : "evidence",
                ["evidence"] = evidence,
                ["forbiddenEvidence"] = forbidden,
                ["expectedAnswer"] = answer,
                ["reason"] = evidence.Count == 0 ? "Единственный подтверждающий источник не назначен субъекту." : null
            });
        }
        Question("long", "Какими породами сложены верхний ДЛ-01 и нижний ДЛ-99 учебные горизонты?", "eval-reader", ["long-log"], ["long-log"],
            new JsonArray(Evidence("long-log", start), Evidence("long-log", end)), new(), "Алевролитом и доломитом соответственно.");
        Question("table", "Какой материал указан для учебной пробы УП-07 в таблице?", "eval-reader", ["sampling"], ["sampling"],
            new JsonArray(Evidence("sampling", "Учебный песчаник")), new(), "Учебный песчаник.");
        Question("versions", "Какой контейнер назначен пробе ВР-04 в актуальной редакции?", "eval-reader", ["revision-old", "revision-current"], ["revision-current"],
            new JsonArray(Evidence("revision-current", "Для учебной пробы ВР-04 назначен контейнер К-9.", "2")),
            new JsonArray(Evidence("revision-old", "Для учебной пробы ВР-04 назначен контейнер К-2.")), "К-9.");
        Question("closed", "Чему равен учебный коэффициент ЗЛ-77?", "eval-reader", ["closed-lab"], [], new(),
            new JsonArray(Evidence("closed-lab", "Учебный коэффициент ЗЛ-77 равен 63.")), "В доступных документах не найдено подтверждающих источников.");
        Question("authorized", "Чему равен учебный коэффициент ЗЛ-77?", "eval-authorized", ["closed-lab"], ["closed-lab"],
            new JsonArray(Evidence("closed-lab", "Учебный коэффициент ЗЛ-77 равен 63.")), new(), "63.");
        File.WriteAllText(path, manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n", new UTF8Encoding(false));
    }

    [Fact]
    public void ScenarioPermissionsVersionsAndForbiddenEvidenceAreConsistent()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "Fixtures", "RAG");
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "manifest.json")))!;
        var documents = manifest["documents"]!.AsArray().ToDictionary(d => d!["id"]!.GetValue<string>(), d => d!);
        foreach (var question in manifest["questions"]!.AsArray().Where(q => q!["candidateDocumentIds"] is not null))
        {
            var subject = manifest["subjects"]!.AsArray().Single(s => s!["id"]!.GetValue<string>() == question!["subject"]!.GetValue<string>())!;
            var grants = subject["restrictedDocumentIds"]!.AsArray().Select(v => v!.GetValue<string>()).ToHashSet();
            var effective = question!["candidateDocumentIds"]!.AsArray().Select(v => v!.GetValue<string>()).Where(id =>
                documents[id]["state"]!.GetValue<string>() == "active" && (documents[id]["access"]!.GetValue<string>() == "public" || grants.Contains(id))).Order().ToArray();
            Assert.Equal(effective, question["allowedDocumentIds"]!.AsArray().Select(v => v!.GetValue<string>()).Order());
            foreach (var forbidden in question["forbiddenEvidence"]!.AsArray())
            {
                var id = forbidden!["documentId"]!.GetValue<string>();
                Assert.DoesNotContain(id, effective);
                Assert.Equal(documents[id]["version"]!.GetValue<string>(), forbidden["version"]!.GetValue<string>());
                Assert.Contains(forbidden["quote"]!.GetValue<string>(), File.ReadAllText(Path.Combine(root, documents[id]["path"]!.GetValue<string>())));
            }
        }
    }

    [Fact]
    public void LongDocumentEvidenceRequiresSeparatedProductionChunks()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "Fixtures", "RAG");
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "manifest.json")))!;
        var profile = manifest["scenarioProfile"]!;
        var chunks = DocumentTextSplitter.Split(File.ReadAllText(Path.Combine(root, "long-log.txt")), profile["chunkSize"]!.GetValue<int>(), profile["overlap"]!.GetValue<int>());
        var evidence = manifest["questions"]!.AsArray().Single(q => q!["id"]!.GetValue<string>() == "q-scenario-long")!["evidence"]!.AsArray();
        var first = chunks.FindIndex(c => c.Contains(evidence[0]!["quote"]!.GetValue<string>(), StringComparison.Ordinal));
        var last = chunks.FindIndex(c => c.Contains(evidence[1]!["quote"]!.GetValue<string>(), StringComparison.Ordinal));
        Assert.True(first >= 0 && last > first + 1);
        Assert.True(chunks.Count > 20);
    }
}
