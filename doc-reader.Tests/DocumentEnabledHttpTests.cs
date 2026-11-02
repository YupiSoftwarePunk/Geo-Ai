using System.Net;
using Xunit;
using Host = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

public sealed class DocumentEnabledHttpTests
{
    private const string Path = "/api/admin/documents/40000000-0000-0000-0000-000000000001/enabled";
    [Theory]
    [InlineData("user")]
    [InlineData("department_head")]
    [InlineData("auditor")]
    public async Task OtherRolesCannotChangeState(string role)
    {
        await using var host = await Host.StartAsync(); await host.LoginAsync(role);
        using var response = await host.SendAsync(HttpMethod.Put, Path, """{"isEnabled":false}""");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"isEnabled\":null}")]
    [InlineData("{\"isEnabled\":\"false\"}")]
    public async Task ExplicitBooleanIsRequired(string body)
    {
        await using var host = await Host.StartAsync(); await host.LoginAsync("admin");
        using var response = await host.SendAsync(HttpMethod.Put, Path, body);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task MissingCsrfAndEmptyUuidDoNotReachTheCommand()
    {
        await using var host = await Host.StartAsync(); await host.LoginAsync("admin");
        using var csrf = await host.SendAsync(HttpMethod.Put, Path, """{"isEnabled":false}""", csrf: false);
        Assert.Equal(HttpStatusCode.BadRequest, csrf.StatusCode);
        using var id = await host.SendAsync(HttpMethod.Put, Path.Replace("40000000-0000-0000-0000-000000000001", Guid.Empty.ToString()), """{"isEnabled":false}""");
        Assert.Equal(HttpStatusCode.BadRequest, id.StatusCode);
    }
}
