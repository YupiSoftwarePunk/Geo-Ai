using System.Text.Json;
using System.Text.Json.Nodes;
using doc_reader.Contracts;
using doc_reader.Contracts.Draft;
using Xunit;

namespace doc_reader.Tests;

public sealed class ContractSerializationTests
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    [Fact]
    public void ExistingPayloadExamplesKeepTheirWireShape()
    {
        using var examples = Read("current.json");
        RoundTrip<ChatSummaryResponse>(examples, "chat");
        RoundTrip<ChatMessageResponse>(examples, "message");
        RoundTrip<UserResponse>(examples, "user");
        RoundTrip<QueryResponse>(examples, "query");
        RoundTrip<CsrfTokenResponse>(examples, "csrf");
    }

    [Fact]
    public void DraftPayloadExamplesAreConsumableAsDeclaredDtos()
    {
        using var examples = Read("draft.json");
        RoundTrip<AgentResponse>(examples, "agent");
        RoundTrip<AgentConfigurationResponse>(examples, "agentConfiguration");
        RoundTrip<DocumentResponse>(examples, "document");
        RoundTrip<ProcessingJobResponse>(examples, "job");
        RoundTrip<DocumentCitation>(examples, "citation");
        var document = examples.RootElement.GetProperty("document").Deserialize<DocumentResponse>(WebJson)!;
        Assert.Equal(ProcessingStatus.SucceededWithWarnings, document.Status);
        Assert.Null(document.Failure);
        Assert.Single(document.Warnings);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("\"unknown\"")]
    public void DraftStatesRejectNumericAndUndefinedValues(string json)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<AgentStatus>(json, WebJson));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ProcessingStatus>(json, WebJson));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<JobKind>(json, WebJson));
    }

    [Fact]
    public void AdministrativePayloadContainsNoPasswordHashOrStorageCredentials()
    {
        var response = new UserResponse(Guid.NewGuid(), "fixture-user", "admin", DateTime.UtcNow);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(response, WebJson));
        Assert.Equal(new[] { "id", "username", "role", "createdAtUtc" }, json.RootElement.EnumerateObject().Select(property => property.Name));
        using var examples = Read("draft.json");
        var publicAgent = examples.RootElement.GetProperty("agent").Deserialize<AgentResponse>(WebJson)!;
        using var agentJson = JsonDocument.Parse(JsonSerializer.Serialize(publicAgent, WebJson));
        Assert.Equal(new[] { "id", "name", "description", "status" }, agentJson.RootElement.EnumerateObject().Select(property => property.Name));
    }

    private static JsonDocument Read(string name) => JsonDocument.Parse(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Contracts", name)));

    private static void RoundTrip<T>(JsonDocument examples, string key)
    {
        var example = examples.RootElement.GetProperty(key);
        var value = example.Deserialize<T>(WebJson);
        Assert.NotNull(value);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(example.GetRawText()), JsonSerializer.SerializeToNode(value, WebJson)),
            $"JSON shape differs from the declared {typeof(T).Name} contract.");
    }
}
