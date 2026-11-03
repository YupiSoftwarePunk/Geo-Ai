using System.Net;
using Xunit;
using Host = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

public sealed class DocumentSourcesHttpTests
{
    private const string Route = "/api/admin/documents/40000000-0000-0000-0000-000000000001/sources";
    [Theory]
    [InlineData("user")]
    [InlineData("department_head")]
    [InlineData("knowledge_admin")]
    [InlineData("auditor")]
    public async Task OnlySystemAdminCanReassignSources(string role)
    {
        await using var host = await Host.StartAsync(); await host.LoginAsync(role);
        using var response = await host.SendAsync(HttpMethod.Put, Route, """{"knowledgeSourceIds":[]}""");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"knowledgeSourceIds\":null}")]
    [InlineData("{\"knowledgeSourceIds\":[\"00000000-0000-0000-0000-000000000000\"]}")]
    [InlineData("{\"knowledgeSourceIds\":[\"invalid\"]}")]
    public async Task InvalidSourceListsAreRejected(string body)
    {
        await using var host = await Host.StartAsync(); await host.LoginAsync("admin");
        using var response = await host.SendAsync(HttpMethod.Put, Route, body);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task CsrfAndNonEmptyDocumentIdAreRequired()
    {
        await using var host = await Host.StartAsync(); await host.LoginAsync("admin");
        using var csrf = await host.SendAsync(HttpMethod.Put, Route, """{"knowledgeSourceIds":[]}""", csrf: false);
        Assert.Equal(HttpStatusCode.BadRequest, csrf.StatusCode);
        using var id = await host.SendAsync(HttpMethod.Put, Route.Replace("40000000-0000-0000-0000-000000000001", Guid.Empty.ToString()), """{"knowledgeSourceIds":[]}""");
        Assert.Equal(HttpStatusCode.BadRequest, id.StatusCode);
    }
}
