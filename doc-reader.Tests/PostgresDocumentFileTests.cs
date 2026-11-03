using System.Net;
using System.Net.Http.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Documents;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Authentication;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;
using Host = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresDocumentFileTests
{
    [PostgreSqlFact]
    public async Task AdministratorUsesRealRoleAndOpaqueFileReferencesWithoutCreatingDocuments()
    {
        await using var isolated = await Database.CreateAsync(); var actor = User("admin");
        await using (var db = isolated.CreateContext()) { await db.Database.MigrateAsync(); db.Users.Add(actor); await db.SaveChangesAsync(); }
        await using var host = await Start(isolated);
        var root = host.Services.GetRequiredService<BackendOptions>().Storage.DocumentRoot;
        await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "PRIVATE_BODY");
        await File.WriteAllTextAsync(Path.Combine(root, "b.md"), "PRIVATE_BODY");
        await Login(host, actor.Username);
        using var page = await host.SendAsync(HttpMethod.Get, "/api/admin/document-files?limit=1");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode); Assert.Equal("true", page.Headers.GetValues("X-Has-More").Single());
        var first = Assert.Single((await page.Content.ReadFromJsonAsync<ServerDocumentFileResponse[]>())!); Assert.Equal("a.txt", first.FileName);
        using var next = await host.SendAsync(HttpMethod.Get, "/api/admin/document-files?offset=1&limit=1");
        Assert.Equal("b.md", Assert.Single((await next.Content.ReadFromJsonAsync<ServerDocumentFileResponse[]>())!).FileName);
        await using var scope = host.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<DocumentFileService>();
        Assert.Equal("a.txt", (await service.ResolveForRegistrationAsync(actor.Id, first.SourceFileId, default)).RelativePath);
        await using (var db = isolated.CreateContext())
        {
            Assert.Empty(await db.Documents.ToArrayAsync());
            await db.Users.Where(user => user.Id == actor.Id).ExecuteUpdateAsync(update => update.SetProperty(user => user.Role, "user"));
        }
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => service.ResolveForRegistrationAsync(actor.Id, first.SourceFileId, default));
        Assert.Equal(0, host.Generator.Calls);
    }

    [PostgreSqlFact]
    public async Task OtherRolesCannotListOrResolveEvenThroughApplicationService()
    {
        await using var isolated = await Database.CreateAsync();
        var users = new[] { "user", "department_head", "knowledge_admin", "auditor" }.Select(User).ToArray();
        await using (var db = isolated.CreateContext()) { await db.Database.MigrateAsync(); db.Users.AddRange(users); await db.SaveChangesAsync(); }
        var files = new ForbiddenCatalog();
        await using var host = await Start(isolated, files);
        foreach (var user in users)
        {
            await Login(host, user.Username);
            using var response = await host.SendAsync(HttpMethod.Get, "/api/admin/document-files"); Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            await using var scope = host.Services.CreateAsyncScope();
            await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => scope.ServiceProvider.GetRequiredService<DocumentFileService>()
                .ResolveForRegistrationAsync(user.Id, "not-a-file-reference", default));
        }
        Assert.Equal(0, files.Calls); Assert.Equal(0, host.Generator.Calls);
    }

    private static Task<Host> Start(Database database, IDocumentFileCatalog? files = null) => Host.StartAsync(configureServices: services =>
    {
        services.AddScoped(_ => database.CreateContext()); services.AddScoped<IAccountStore, EfAccountStore>();
        services.AddScoped<IDocumentCatalogStore, EfDocumentCatalogStore>();
        if (files is not null) services.AddSingleton(files);
    });
    private static async Task Login(Host host, string name)
    {
        using var response = await host.SendAsync(HttpMethod.Post, "/api/auth/login", System.Text.Json.JsonSerializer.Serialize(new { username = name, password = "SERVER_FILE_TEST_PASSWORD" }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
    private static AppUser User(string role)
    { var user = new AppUser { Username = role, NormalizedUsername = role.ToUpperInvariant(), Role = role }; user.PasswordHash = new UserPasswordHasher().Hash(user, "SERVER_FILE_TEST_PASSWORD"); return user; }
    private sealed class ForbiddenCatalog : IDocumentFileCatalog
    {
        internal int Calls;
        public Task<IReadOnlyList<ServerDocumentFileResponse>> ListAsync(int offset, int limit, CancellationToken token)
        { Calls++; throw new InvalidOperationException("Unauthorized storage access."); }
        public Task<DocumentFileSelection> ResolveAsync(string sourceFileId, CancellationToken token)
        { Calls++; throw new InvalidOperationException("Unauthorized storage access."); }
    }
}
