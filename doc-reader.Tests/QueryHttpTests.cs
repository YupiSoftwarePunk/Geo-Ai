using System.Net;
using System.Net.Http.Json;
using System.Text;
using doc_reader.Application.DTO.Chats;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace doc_reader.Tests;

public sealed class QueryHttpTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task QueryControllerKeepsSuccessfulResponseShape(bool useDocuments)
    {
        await using var app = await ChatMessageHttpTests.StartAsync();
        using var client = app.GetTestClient();
        using var response = await client.PostAsJsonAsync("/query", new { prompt = "hello", useDocuments });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<QueryResponse>();
        Assert.Equal("answer", result!.Answer);
        Assert.Equal(useDocuments, result.UsedDocuments);
        Assert.Equal(useDocuments ? 1 : 0, result.DocumentsSearched);
        Assert.Equal(useDocuments ? new[] { "test.txt" } : Array.Empty<string>(), result.Sources);
    }

    [Theory]
    [InlineData("{\"prompt\":\"   \"}")]
    [InlineData("{\"prompt\":\"hello\",\"useDocuments\":\"invalid\"}")]
    public async Task InvalidQueryDoesNotCallGenerator(string json)
    {
        await using var app = await ChatMessageHttpTests.StartAsync();
        using var client = app.GetTestClient();
        using var response = await client.PostAsync("/query", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, app.Services.GetRequiredService<ApplicationServicesTests.FakeGenerator>().Calls);
    }
}
