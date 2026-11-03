using System.Net;
using System.Net.Http.Json;
using doc_reader.Api.Fixtures;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Documents;
using doc_reader.Application.Models;
using doc_reader.Domain.Entities;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Host = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

public sealed class DocumentAdministrationReadTests
{
    [Theory]
    [InlineData("user", 403)]
    [InlineData("department_head", 403)]
    [InlineData("knowledge_admin", 200)]
    [InlineData("admin", 200)]
    [InlineData("auditor", 403)]
    public async Task ReadRoutesEnforceAdministrativeRoleAndReturnOnlyMetadata(string role, int status)
    {
        var store = new Catalog(); var reader = new PostgresDocumentAdministrationReadTests.NoContentReader();
        await using var host = await Host.StartAsync(configureServices: services =>
        { services.AddSingleton<IDocumentCatalogStore>(store); services.AddSingleton<IDocumentContentReader>(reader); });
        await host.LoginAsync(role);
        using var list = await host.SendAsync(HttpMethod.Get, "/api/admin/documents?limit=1");
        using var detail = await host.SendAsync(HttpMethod.Get, $"/api/admin/documents/{store.Document.Id}");
        Assert.Equal(status, (int)list.StatusCode); Assert.Equal(status, (int)detail.StatusCode);
        if (status == 200)
        {
            var item = (await detail.Content.ReadFromJsonAsync<DocumentAdministrationResponse>())!;
            Assert.Equal("name.txt", item.Document.FileName); Assert.Equal(store.Document.Id.ToString(), item.Document.SourceFileId);
            Assert.Single((await list.Content.ReadFromJsonAsync<DocumentAdministrationResponse[]>())!);
            Assert.Equal("false", list.Headers.GetValues("X-Has-More").Single());
            Assert.DoesNotContain("PRIVATE_FOLDER", await detail.Content.ReadAsStringAsync());
        }
        else Assert.Equal(0, store.Calls);
        Assert.Equal(0, reader.Calls); Assert.Equal(0, host.Generator.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FixtureSelectionCannotReplaceAdministrativeReadOrMissingId(bool enabled)
    {
        await using var host = await Host.StartAsync(configureServices: services => services.AddSingleton(new ApiFixtureOptions(enabled)));
        await host.LoginAsync("admin"); host.Client.DefaultRequestHeaders.Add("X-Fixture-Scenario", "AdminDocuments_Get.success");
        using var list = await host.SendAsync(HttpMethod.Get, "/api/admin/documents");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode); Assert.Empty((await list.Content.ReadFromJsonAsync<DocumentAdministrationResponse[]>())!);
        using var detail = await host.SendAsync(HttpMethod.Get, $"/api/admin/documents/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, detail.StatusCode);
        Assert.False(list.Headers.Contains("X-API-Implementation")); Assert.False(detail.Headers.Contains("X-Fixture-Scenario"));
    }

    [Theory]
    [InlineData("/api/admin/documents?limit=0")]
    [InlineData("/api/admin/documents?offset=-1")]
    [InlineData("/api/admin/documents/invalid")]
    public async Task InvalidReadParametersUse400(string path)
    {
        await using var host = await Host.StartAsync(); await host.LoginAsync("admin");
        using var response = await host.SendAsync(HttpMethod.Get, path); Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private sealed class Catalog : EmptyDocumentCatalogStore
    {
        internal readonly Document Document = new() { RelativePath = "PRIVATE_FOLDER/source.txt", FileName = "PRIVATE_FOLDER/name.txt", ContentHash = new string('a', 64) };
        internal int Calls;
        public override Task<IReadOnlyList<DocumentCatalogEntry>> ListAdministrationAsync(Guid actor, int offset, int limit, CancellationToken token)
        { Calls++; return Task.FromResult<IReadOnlyList<DocumentCatalogEntry>>(new[] { new DocumentCatalogEntry(Document, null) }.Skip(offset).Take(limit).ToArray()); }
        public override Task<DocumentCatalogEntry?> FindAdministrationAsync(Guid actor, Guid id, CancellationToken token)
        { Calls++; return Task.FromResult(id == Document.Id ? new DocumentCatalogEntry(Document, null) : null); }
    }
}
