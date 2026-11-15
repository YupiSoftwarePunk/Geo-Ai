using System.Net;
using doc_reader.Application.Contracts;
using doc_reader.Application.Models;
using doc_reader.Application.DTO.Documents;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Host = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

public sealed class DocumentRegistrationHttpTests
{
    [Fact]
    public async Task ImageOnlyPdfRegistrationReportsPossibleOcrWithoutSavingDocument()
    {
        var directory = Directory.CreateTempSubdirectory("geo-ai-ocr-registration-");
        try
        {
            var path = Path.Combine(directory.FullName, "scan.pdf");
            await File.WriteAllBytesAsync(path, PdfOcrDetectionTests.BuildPdf(false, true));
            var info = new FileInfo(path);
            var selected = new DocumentFileSelection("scan.pdf", info.Length, info.LastWriteTimeUtc);
            var options = doc_reader.Infrastructure.Configuration.BackendOptions.Read(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(), directory.FullName)
                with
            { Storage = new(directory.FullName, directory.FullName) };
            await using var host = await Host.StartAsync(configureServices: services =>
            {
                services.AddSingleton<IDocumentCatalogStore>(new Administrator());
                services.AddSingleton<IDocumentFileCatalog>(new Selection(selected));
                services.AddSingleton<IDocumentContentReader>(new doc_reader.Infrastructure.Documents.DocumentContentReader(options, TestDocumentLimits.Settings));
            });
            await host.LoginAsync("admin");
            using var response = await host.SendAsync(HttpMethod.Post, "/api/admin/documents", """{"sourceFileId":"selected","knowledgeSourceIds":[],"access":{"userIds":[],"groupIds":[]}}""");
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync();
            Assert.Contains("possible_ocr_required", body); Assert.DoesNotContain(path, body);
        }
        finally { directory.Delete(true); }
    }
    [Fact]
    public async Task InvalidEncodingReturnsSafeExtractionErrorInsteadOfStorageFailure()
    {
        var selected = new DocumentFileSelection("file.txt", 2, DateTime.UtcNow);
        await using var host = await Host.StartAsync(configureServices: services =>
        {
            services.AddSingleton<IDocumentCatalogStore>(new Administrator());
            services.AddSingleton<IDocumentFileCatalog>(new Selection(selected));
            services.AddSingleton<IDocumentContentReader>(new InvalidReader());
        });
        await host.LoginAsync("admin");
        using var response = await host.SendAsync(HttpMethod.Post, "/api/admin/documents", """{"sourceFileId":"selected","knowledgeSourceIds":[],"access":{"userIds":[],"groupIds":[]}}""");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("document_extraction_failed", body);
        Assert.DoesNotContain("file.txt", body);
    }

    private sealed class InvalidReader : IDocumentContentReader
    {
        public Task<DocumentContentSnapshot> ReadAsync(string path, CancellationToken token) => throw new doc_reader.Application.Exceptions.DocumentExtractionException(
            new(new("id", "file.txt", "text/plain", new string('a', 64)), "v1", [], errors: [new(ExtractionErrorCode.InvalidEncoding)]));
    }
    [Theory]
    [InlineData("user")]
    [InlineData("department_head")]
    [InlineData("knowledge_admin")]
    [InlineData("auditor")]
    public async Task OnlySystemAdminCanRegister(string role)
    {
        await using var host = await Host.StartAsync();
        await host.LoginAsync(role);
        using var response = await host.SendAsync(HttpMethod.Post, "/api/admin/documents", """{"sourceFileId":"not-a-path","knowledgeSourceIds":[],"access":{"userIds":[],"groupIds":[]}}""");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, host.Generator.Calls);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"sourceFileId\":\"x\",\"access\":{\"userIds\":[],\"groupIds\":[]}}")]
    [InlineData("{\"sourceFileId\":\"x\",\"knowledgeSourceIds\":[\"00000000-0000-0000-0000-000000000000\"],\"access\":{\"userIds\":[],\"groupIds\":[]}}")]
    [InlineData("{\"sourceFileId\":\"x\",\"knowledgeSourceIds\":[],\"access\":{\"userIds\":null,\"groupIds\":[]}}")]
    public async Task InvalidShapeFailsBeforeRegistration(string body)
    {
        await using var host = await Host.StartAsync();
        await host.LoginAsync("admin");
        using var response = await host.SendAsync(HttpMethod.Post, "/api/admin/documents", body);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task RawPathCannotBeUsedAsAFileReference()
    {
        await using var host = await Host.StartAsync(configureServices: services => services.AddSingleton<IDocumentCatalogStore>(new Administrator()));
        await host.LoginAsync("admin");
        using var response = await host.SendAsync(HttpMethod.Post, "/api/admin/documents", """{"sourceFileId":"../private.txt","knowledgeSourceIds":[],"access":{"userIds":[],"groupIds":[]}}""");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("invalid_source_file", await response.Content.ReadAsStringAsync());
        Assert.DoesNotContain("private.txt", await response.Content.ReadAsStringAsync());
    }

    private sealed class Administrator : EmptyDocumentCatalogStore
    { public override Task<bool> IsSystemAdministratorAsync(Guid actorId, CancellationToken token) => Task.FromResult(true); }

    [Fact]
    public async Task FileChangedBetweenSelectionAndExtractionCannotBeRegistered()
    {
        var selected = new DocumentFileSelection("file.txt", 1, DateTime.UtcNow);
        await using var host = await Host.StartAsync(configureServices: services =>
        {
            services.AddSingleton<IDocumentCatalogStore>(new Administrator());
            services.AddSingleton<IDocumentFileCatalog>(new Selection(selected));
            services.AddSingleton<IDocumentContentReader>(new ChangedReader(selected));
        });
        await host.LoginAsync("admin");
        using var response = await host.SendAsync(HttpMethod.Post, "/api/admin/documents", """{"sourceFileId":"selected","knowledgeSourceIds":[],"access":{"userIds":[],"groupIds":[]}}""");
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("source_file_changed", await response.Content.ReadAsStringAsync());
    }
    private sealed class Selection(DocumentFileSelection selected) : IDocumentFileCatalog
    {
        public Task<DocumentFileSelection> ResolveAsync(string id, CancellationToken token) => Task.FromResult(selected);
        public Task<IReadOnlyList<ServerDocumentFileResponse>> ListAsync(int offset, int limit, CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class ChangedReader(DocumentFileSelection selected) : IDocumentContentReader
    {
        public Task<DocumentContentSnapshot> ReadAsync(string path, CancellationToken token) =>
            Task.FromResult(new DocumentContentSnapshot("changed", "hash", path, "text/plain", selected.SizeBytes + 1, selected.ModifiedAtUtc, "extraction", []));
    }
}
