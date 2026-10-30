using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using doc_reader.Api.Fixtures;
using doc_reader.Application.DTO.Documents;
using doc_reader.Application.DTO.Errors;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using TestHost = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

public sealed class DocumentCatalogHttpTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CatalogUsesRealEmptyStorageRegardlessOfFixtureHeaders(bool fixtures)
    {
        await using var host = await TestHost.StartAsync(configureServices: services => services.AddSingleton(new ApiFixtureOptions(fixtures)));
        await host.LoginAsync("user");
        host.Client.DefaultRequestHeaders.Add("X-Fixture-Scenario", "Documents_List.success");
        using var list = await host.SendAsync(HttpMethod.Get, "/api/documents?limit=1");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Empty((await list.Content.ReadFromJsonAsync<DocumentResponse[]>())!);
        Assert.Equal("false", list.Headers.GetValues("X-Has-More").Single());
        Assert.False(list.Headers.Contains("X-API-Implementation"));
        using var get = await host.SendAsync(HttpMethod.Get, "/api/documents/40000000-0000-0000-0000-000000000001");
        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal("not_found", (await get.Content.ReadFromJsonAsync<ApiErrorResponse>())!.Code);
        var schema = JsonNode.Parse(await host.Client.GetStringAsync("/openapi/v1.json"))!;
        Assert.NotNull(schema["paths"]!["/api/documents"]!["get"]);
        Assert.NotNull(schema["paths"]!["/api/documents/{documentId}"]!["get"]!["responses"]!["404"]);
        var status = HttpContractSchema.BuildSchema(schema, schema["components"]!["schemas"]!["DocumentResponse"]!["properties"]!["status"]!);
        Assert.True(HttpContractSchema.IsValid(status, null));
        Assert.True(HttpContractSchema.IsValid(status, JsonValue.Create("queued")));
        Assert.False(HttpContractSchema.IsValid(status, JsonValue.Create("not_a_status")));
        var stubs = JsonNode.Parse(await host.Client.GetStringAsync("/openapi/fixtures.json"))!;
        Assert.Null(stubs["paths"]!["/api/documents"]);
        Assert.NotNull(stubs["paths"]!["/api/documents/{documentId}/download"]);
    }
}
