using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using W = DocumentFormat.OpenXml.Wordprocessing;
using S = DocumentFormat.OpenXml.Spreadsheet;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Writer;
using UglyToad.PdfPig.Core;
using Xunit;

namespace doc_reader.Tests;

public sealed class RagCorpusTests
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly (string Id, string File, string Quote, string Question)[] Cases =
    [
        ("passport", "passport.pdf", "Учебная скважина РГ-101 имеет глубину 124 метра.", "Какова глубина учебной скважины РГ-101?"),
        ("sampling", "sampling.docx", "Интервал отбора пробы УП-07 составляет 18–21 метр.", "Каков интервал отбора пробы УП-07?"),
        ("glossary", "glossary.txt", "В учебном словаре термин керн означает цилиндрический образец породы.", "Что означает термин керн в учебном словаре?"),
        ("procedure", "procedure.md", "Учебный образец ОБ-12 хранится в контейнере К-8.", "В каком контейнере хранится учебный образец ОБ-12?"),
        ("density", "density.csv", "ПР-03;2.65;г/см3", "Какова плотность учебной пробы ПР-03 и единица измерения?"),
        ("laboratory", "laboratory.xlsx", "ЛБ-09", "Какова пористость учебной пробы ЛБ-09?")
    ];

    [Fact]
    public void ManifestFilesAndGoldenEvidenceAreConsistent()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "Fixtures", "RAG");
        if (Environment.GetEnvironmentVariable("GEO_AI_UPDATE_RAG_CORPUS") == "1")
        {
            var repo = new DirectoryInfo(AppContext.BaseDirectory);
            while (repo is not null && !File.Exists(Path.Combine(repo.FullName, "doc-reader.slnx"))) repo = repo.Parent;
            Assert.NotNull(repo);
            root = Path.Combine(repo.FullName, "doc-reader.Tests", "Fixtures", "RAG");
            Generate(root);
        }
        if (Environment.GetEnvironmentVariable("GEO_AI_UPDATE_RAG_SCENARIOS") == "1")
        {
            var repo = new DirectoryInfo(AppContext.BaseDirectory);
            while (repo is not null && !File.Exists(Path.Combine(repo.FullName, "doc-reader.slnx"))) repo = repo.Parent;
            Assert.NotNull(repo);
            root = Path.Combine(repo.FullName, "doc-reader.Tests", "Fixtures", "RAG");
            RagCorpusScenarios.Update(root);
        }
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "manifest.json")))!;
        Assert.Equal("synthetic", manifest["origin"]!.GetValue<string>());
        Assert.Equal("rag-ru-v2", manifest["corpusVersion"]!.GetValue<string>());
        var documents = manifest["documents"]!.AsArray();
        Assert.Equal(10, documents.Count);
        Assert.Equal(10, documents.Select(d => d!["id"]!.GetValue<string>()).Distinct().Count());
        Assert.Equal(new[] { ".csv", ".docx", ".md", ".pdf", ".txt", ".xlsx" }, documents.Select(d => Path.GetExtension(d!["path"]!.GetValue<string>())).Distinct().Order());
        var text = new Dictionary<string, string>();
        foreach (var document in documents)
        {
            var relative = document!["path"]!.GetValue<string>();
            Assert.Equal(Path.GetFileName(relative), relative);
            var path = Path.Combine(root, relative);
            Assert.Equal(document["sha256"]!.GetValue<string>(), Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))));
            Assert.Contains(document["access"]!.GetValue<string>(), new[] { "public", "restricted" });
            text.Add(document["id"]!.GetValue<string>(), ReadEvidence(path));
        }
        var questions = manifest["questions"]!.AsArray();
        Assert.Equal(12, questions.Count);
        Assert.Equal(12, questions.Select(q => q!["id"]!.GetValue<string>()).Distinct().Count());
        foreach (var question in questions)
        {
            Assert.False(string.IsNullOrWhiteSpace(question!["question"]!.GetValue<string>()));
            Assert.Contains(question["subject"]!.GetValue<string>(), new[] { "eval-reader", "eval-authorized" });
            Assert.All(question["allowedDocumentIds"]!.AsArray(), id => Assert.True(text.ContainsKey(id!.GetValue<string>())));
            var evidence = question["evidence"]!.AsArray();
            if (question["expectedOutcome"]!.GetValue<string>() == "no_evidence")
            {
                Assert.Empty(evidence);
                Assert.False(string.IsNullOrWhiteSpace(question["reason"]!.GetValue<string>()));
                continue;
            }
            Assert.Equal("evidence", question["expectedOutcome"]!.GetValue<string>());
            Assert.NotEmpty(evidence);
            foreach (var item in evidence)
            {
                var id = item!["documentId"]!.GetValue<string>();
                Assert.Contains(id, question["allowedDocumentIds"]!.AsArray().Select(v => v!.GetValue<string>()));
                Assert.Equal(documents.Single(d => d!["id"]!.GetValue<string>() == id)!["version"]!.GetValue<string>(), item["version"]!.GetValue<string>());
                Assert.Contains(item["quote"]!.GetValue<string>(), text[id]);
                Assert.False(string.IsNullOrWhiteSpace(item["locator"]!.GetValue<string>()));
            }
        }
    }

    private static string ReadEvidence(string path)
    {
        switch (Path.GetExtension(path))
        {
            case ".pdf":
                using (var pdf = PdfDocument.Open(path)) return string.Join("\n", pdf.GetPages().Select(p => p.Text));
            case ".docx":
                using (var word = WordprocessingDocument.Open(path, false)) return string.Join("\n", word.MainDocumentPart!.Document!.Descendants<W.Text>().Select(t => t.Text));
            case ".xlsx":
                using (var sheet = SpreadsheetDocument.Open(path, false)) return string.Join("\n", sheet.WorkbookPart!.WorksheetParts.SelectMany(p => p.Worksheet!.Descendants<S.Cell>()).Select(c => c.InnerText));
            default: return File.ReadAllText(path);
        }
    }

    private static void Generate(string root)
    {
        var fontPath = Environment.GetEnvironmentVariable("GEO_AI_CORPUS_FONT");
        Assert.True(File.Exists(fontPath), "Set GEO_AI_CORPUS_FONT to a local Cyrillic TrueType font for explicit generation only.");
        Directory.CreateDirectory(root);
        var builder = new PdfDocumentBuilder();
        var font = builder.AddTrueTypeFont(File.ReadAllBytes(fontPath!));
        var page = builder.AddPage(595, 842);
        page.AddText("Синтетический паспорт скважины — BE-28", 16, new PdfPoint(40, 790), font);
        page.AddText("Вымышленные сведения для тестирования RAG.", 12, new PdfPoint(40, 755), font);
        page.AddText(Cases[0].Quote, 12, new PdfPoint(40, 720), font);
        File.WriteAllBytes(Path.Combine(root, Cases[0].File), builder.Build());
        using (var word = WordprocessingDocument.Create(Path.Combine(root, Cases[1].File), WordprocessingDocumentType.Document))
        {
            var main = word.AddMainDocumentPart();
            static W.Paragraph Paragraph(string text) => new(new W.Run(new W.Text(text)));
            var body = new W.Body(Paragraph("Синтетический журнал отбора проб — BE-28"), Paragraph(Cases[1].Quote));
            body.Append(new W.Table(
                new W.TableRow(new W.TableCell(Paragraph("Проба")), new W.TableCell(Paragraph("Материал"))),
                new W.TableRow(new W.TableCell(Paragraph("УП-07")), new W.TableCell(Paragraph("Учебный песчаник")))));
            main.Document = new W.Document(body);
        }
        File.WriteAllText(Path.Combine(root, Cases[2].File), "Синтетический учебный словарь — BE-28\n" + Cases[2].Quote + "\n", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(root, Cases[3].File), "# Синтетический порядок хранения — BE-28\n\n" + Cases[3].Quote + "\n", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(root, Cases[4].File), "Проба;Плотность;Единица\n" + Cases[4].Quote + "\n", new UTF8Encoding(false));
        using (var workbook = SpreadsheetDocument.Create(Path.Combine(root, Cases[5].File), SpreadsheetDocumentType.Workbook))
        {
            var main = workbook.AddWorkbookPart(); main.Workbook = new S.Workbook();
            var sheet = main.AddNewPart<WorksheetPart>();
            static S.Cell Cell(string address, string value) => new(new S.InlineString(new S.Text(value))) { CellReference = address, DataType = S.CellValues.InlineString };
            sheet.Worksheet = new S.Worksheet(new S.SheetData(
                new S.Row(Cell("A1", "Проба"), Cell("B1", "Примечание"), Cell("C1", "Пористость, %")) { RowIndex = 1 },
                new S.Row(Cell("A2", "ЛБ-09"), Cell("C2", "17")) { RowIndex = 2 }));
            main.Workbook.Append(new S.Sheets(new S.Sheet { Id = main.GetIdOfPart(sheet), SheetId = 1, Name = "Учебные данные" }));
        }
        var documents = Cases.Select(c => new { id = c.Id, path = c.File, version = "1", access = "public", sha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(root, c.File)))) }).ToArray();
        var questions = Cases.Select((c, i) => new JsonObject
        {
            ["id"] = "q-" + c.Id,
            ["question"] = c.Question,
            ["subject"] = "eval-reader",
            ["scenario"] = "format-baseline",
            ["allowedDocumentIds"] = new JsonArray(JsonValue.Create(c.Id)),
            ["expectedOutcome"] = "evidence",
            ["evidence"] = new JsonArray(new JsonObject
            {
                ["documentId"] = c.Id,
                ["version"] = "1",
                ["quote"] = c.Quote,
                ["locator"] = i == 0 ? "page:1" : i == 5 ? "Учебные данные!A2:C2; C2=17" : "text",
                ["page"] = i == 0 ? JsonValue.Create(1) : null
            }),
            ["expectedAnswer"] = i == 5 ? "17 %" : c.Quote
        }).ToList();
        questions[5]["evidence"]!.AsArray().Add(new JsonObject { ["documentId"] = "laboratory", ["version"] = "1", ["quote"] = "17", ["locator"] = "Учебные данные!C2" });
        questions.Add(new JsonObject
        {
            ["id"] = "q-absent",
            ["question"] = "Какова температура на Венере по этим документам?",
            ["subject"] = "eval-reader",
            ["scenario"] = "absent-fact",
            ["allowedDocumentIds"] = new JsonArray(Cases.Select(c => (JsonNode?)JsonValue.Create(c.Id)).ToArray()),
            ["expectedOutcome"] = "no_evidence",
            ["evidence"] = new JsonArray(),
            ["reason"] = "В корпусе отсутствуют сведения о планете Венера."
        });
        File.WriteAllText(Path.Combine(root, "manifest.json"), JsonSerializer.Serialize(new { schemaVersion = 1, corpusVersion = "rag-ru-v1", origin = "synthetic", documents, questions }, Json) + "\n", new UTF8Encoding(false));
        RagCorpusScenarios.Update(root);
    }
}
