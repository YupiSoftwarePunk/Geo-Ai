using System.Net;
using System.Net.Http.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Documents;
using doc_reader.Infrastructure.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Host = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

public sealed class DocumentFileHttpTests
{
    [Theory]
    [InlineData("user", 403)]
    [InlineData("department_head", 403)]
    [InlineData("knowledge_admin", 403)]
    [InlineData("admin", 200)]
    [InlineData("auditor", 403)]
    public async Task OnlySystemAdminCanBrowseServerFiles(string role, int status)
    {
        await using var host = await Host.StartAsync(configureServices: services => services.AddSingleton<IDocumentCatalogStore>(new Administrator()));
        var root = host.Services.GetRequiredService<BackendOptions>().Storage.DocumentRoot;
        await File.WriteAllTextAsync(Path.Combine(root, "file.txt"), "PRIVATE_BODY");
        await host.LoginAsync(role);
        using var response = await host.SendAsync(HttpMethod.Get, "/api/admin/document-files?limit=1");
        Assert.Equal(status, (int)response.StatusCode);
        if (status == 200)
        {
            var file = Assert.Single((await response.Content.ReadFromJsonAsync<ServerDocumentFileResponse[]>())!);
            Assert.Equal("file.txt", file.FileName); Assert.Equal("false", response.Headers.GetValues("X-Has-More").Single());
            var text = await response.Content.ReadAsStringAsync(); Assert.DoesNotContain("PRIVATE_BODY", text); Assert.DoesNotContain(root, text);
        }
        Assert.Equal(0, host.Generator.Calls);
    }

    [Fact]
    public async Task InvalidPaginationAndMissingStorageHaveSafeResponses()
    {
        await using var host = await Host.StartAsync(configureServices: services => services.AddSingleton<IDocumentCatalogStore>(new Administrator()));
        await host.LoginAsync("admin");
        using var invalid = await host.SendAsync(HttpMethod.Get, "/api/admin/document-files?limit=0"); Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var root = host.Services.GetRequiredService<BackendOptions>().Storage.DocumentRoot; Directory.Delete(root);
        using var unavailable = await host.SendAsync(HttpMethod.Get, "/api/admin/document-files");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode); Assert.DoesNotContain(root, await unavailable.Content.ReadAsStringAsync());
    }
    private sealed class Administrator : EmptyDocumentCatalogStore
    { public override Task<bool> IsSystemAdministratorAsync(Guid actorId, CancellationToken token) => Task.FromResult(true); }
}
