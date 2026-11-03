using System.Net;
using Xunit;
using Host = doc_reader.Tests.ApiErrorHttpTests.TestHost;
namespace doc_reader.Tests;

public sealed class DocumentProcessingHttpTests
{
    [Theory]
    [InlineData("user")]
    [InlineData("department_head")]
    [InlineData("auditor")]
    public async Task OtherRolesCannotRefreshOrDeleteIndex(string role)
    {
        await using var host = await Host.StartAsync(); await host.LoginAsync(role);
        using var refresh = await host.SendAsync(HttpMethod.Post, "/api/admin/documents/40000000-0000-0000-0000-000000000001/refresh");
        using var remove = await host.SendAsync(HttpMethod.Delete, "/api/admin/documents/40000000-0000-0000-0000-000000000001/index");
        Assert.Equal(HttpStatusCode.Forbidden, refresh.StatusCode); Assert.Equal(HttpStatusCode.Forbidden, remove.StatusCode);
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("knowledge_admin")]
    public async Task MissingObjectsDoNotFallBackToFixtures(string role)
    {
        await using var host = await Host.StartAsync(); await host.LoginAsync(role);
        using var refresh = await host.SendAsync(HttpMethod.Post, "/api/admin/documents/40000000-0000-0000-0000-000000000001/refresh");
        using var remove = await host.SendAsync(HttpMethod.Delete, "/api/admin/documents/40000000-0000-0000-0000-000000000001/index");
        Assert.Equal(HttpStatusCode.NotFound, refresh.StatusCode); Assert.Equal(HttpStatusCode.NotFound, remove.StatusCode);
        using var source = await host.SendAsync(HttpMethod.Post, "/api/admin/documents/40000000-0000-0000-0000-000000000001/refresh?knowledgeSourceId=" + Guid.Empty);
        Assert.Equal(HttpStatusCode.BadRequest, source.StatusCode);
    }
}
