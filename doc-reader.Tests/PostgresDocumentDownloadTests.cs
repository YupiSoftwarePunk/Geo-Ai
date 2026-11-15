using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Errors;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Models;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Authentication;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Documents;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;
using TestHost = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresDocumentDownloadTests
{
    [PostgreSqlFact] public Task UserDownload() => VerifyAsync("user");
    [PostgreSqlFact] public Task HeadDownload() => VerifyAsync("department_head");
    [PostgreSqlFact] public Task KnowledgeAdministratorDownload() => VerifyAsync("knowledge_admin");
    [PostgreSqlFact] public Task SystemAdministratorNeedsDocumentAssignment() => VerifyAsync("admin");
    [PostgreSqlFact] public Task AuditorCannotDownloadAssignedFiles() => VerifyAsync("auditor");

    private static async Task VerifyAsync(string role)
    {
        await using var isolated = await Database.CreateAsync();
        var actor = User("reader", role);
        var owner = User("owner", "user");
        byte[] bytes = Encoding.UTF8.GetBytes("REGISTERED_BINARY_CONTENT");
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var direct = Doc(owner.Id, "direct.txt", hash);
        var grouped = Doc(owner.Id, "group.txt", hash);
        var owned = Doc(actor.Id, "owned.txt", hash);
        var privateFile = Doc(owner.Id, "PRIVATE_UNASSIGNED.txt", hash);
        var disabled = Doc(actor.Id, "disabled.txt", hash); disabled.IsEnabled = false;
        var outsideScope = Doc(role == "department_head" ? actor.Id : owner.Id, "other-department.txt", hash);
        var group = new AppGroup { Name = "readers" };
        await using (var database = isolated.CreateContext())
        {
            await database.Database.MigrateAsync();
            database.Users.AddRange(actor, owner);
            database.Groups.Add(group);
            database.GroupMemberships.Add(new() { UserId = actor.Id, GroupId = group.Id });
            database.Documents.AddRange(direct, grouped, owned, privateFile, disabled, outsideScope);
            database.DocumentUserAccess.Add(new() { DocumentId = direct.Id, UserId = actor.Id });
            database.DocumentGroupAccess.Add(new() { DocumentId = grouped.Id, GroupId = group.Id });
            database.DepartmentSharedDocuments.AddRange(new() { DocumentId = direct.Id }, new() { DocumentId = grouped.Id }, new() { DocumentId = owned.Id });
            await database.SaveChangesAsync();
        }
        var files = new HookedFiles();
        await using var host = await TestHost.StartAsync(configureServices: services =>
        {
            services.AddScoped(_ => isolated.CreateContext());
            services.AddScoped<IAccountStore, EfAccountStore>();
            services.AddScoped<IDocumentCatalogStore, EfDocumentCatalogStore>();
            services.AddSingleton<IDocumentFileReader>(provider =>
            {
                files.Inner = new DocumentFileReader(provider.GetRequiredService<BackendOptions>(), settings: TestDocumentLimits.Settings);
                return files;
            });
        });
        var root = host.Services.GetRequiredService<BackendOptions>().Storage.DocumentRoot;
        foreach (var document in new[] { direct, grouped, owned, privateFile, disabled, outsideScope })
            await File.WriteAllBytesAsync(Path.Combine(root, document.RelativePath), bytes);
        using var login = await host.SendAsync(HttpMethod.Post, "/api/auth/login", """{"username":"reader","password":"DOWNLOAD_TEST_PASSWORD"}""");
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        foreach (var id in new[] { privateFile.Id, disabled.Id, outsideScope.Id, Guid.NewGuid() })
            await DeniedAsync(host, id, role == "auditor" ? 403 : 404);
        Assert.Equal(0, files.Calls);
        if (role == "auditor")
        {
            await DeniedAsync(host, direct.Id, 403);
            Assert.Equal(0, files.Calls);
            return;
        }

        host.Client.DefaultRequestHeaders.Add("Range", "bytes=0-2");
        host.Client.DefaultRequestHeaders.Add("If-None-Match", "*");
        foreach (var document in new[] { direct, grouped, owned })
        {
            using var response = await host.SendAsync(HttpMethod.Get, Url(document.Id));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(bytes, await response.Content.ReadAsByteArrayAsync());
            Assert.Equal("application/octet-stream", response.Content.Headers.ContentType!.MediaType);
            Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
            Assert.Contains(document.RelativePath, response.Content.Headers.ContentDisposition.ToString());
            Assert.True(response.Headers.CacheControl!.NoStore);
            Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.False(response.Headers.Contains("X-API-Implementation"));
            Assert.Equal(host.RequestId, response.Headers.GetValues("X-Request-ID").Single());
        }
        // A saved citation is valid only for both the file and extraction version.
        var citation = Url(direct.Id) + "?contentHash=" + hash + "&extractionKey=none";
        using (var valid = await host.SendAsync(HttpMethod.Get, citation))
        { Assert.Equal(HttpStatusCode.OK, valid.StatusCode); Assert.Equal(bytes, await valid.Content.ReadAsByteArrayAsync()); }
        using (var malformed = await host.SendAsync(HttpMethod.Get, Url(direct.Id) + "?contentHash=" + hash))
            Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
        using (var duplicate = await host.SendAsync(HttpMethod.Get, citation + "&extractionKey=none"))
            Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);
        await using (var database = isolated.CreateContext())
            await database.Documents.Where(row => row.Id == direct.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.ExtractionKey, new string('b', 64)));
        var beforeStale = files.Calls;
        using (var stale = await host.SendAsync(HttpMethod.Get, citation)) Assert.Equal(HttpStatusCode.NotFound, stale.StatusCode);
        Assert.Equal(beforeStale, files.Calls);
        var currentCitation = Url(direct.Id) + "?contentHash=" + hash + "&extractionKey=" + new string('b', 64);
        using (var current = await host.SendAsync(HttpMethod.Get, currentCitation))
        { Assert.Equal(HttpStatusCode.OK, current.StatusCode); Assert.Equal(bytes, await current.Content.ReadAsByteArrayAsync()); }
        using (var wrongHash = await host.SendAsync(HttpMethod.Get, Url(direct.Id) + "?contentHash=" + new string('c', 64) + "&extractionKey=" + new string('b', 64)))
            Assert.Equal(HttpStatusCode.NotFound, wrongHash.StatusCode);
        await using (var database = isolated.CreateContext())
            await database.Documents.Where(row => row.Id == direct.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.ExtractionKey, (string?)null));
        files.AfterRead = async () =>
        {
            await using var database = isolated.CreateContext();
            await database.Documents.Where(row => row.Id == direct.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.ExtractionKey, new string('b', 64)));
        };
        using (var raced = await host.SendAsync(HttpMethod.Get, citation)) Assert.Equal(HttpStatusCode.NotFound, raced.StatusCode);
        files.AfterRead = null;
        await using (var database = isolated.CreateContext())
            await database.Documents.Where(row => row.Id == direct.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.ExtractionKey, (string?)null));
        await File.WriteAllTextAsync(Path.Combine(root, direct.RelativePath), "PRIVATE_REPLACED_CONTENT");
        await DeniedAsync(host, direct.Id, 404);
        await File.WriteAllBytesAsync(Path.Combine(root, direct.RelativePath), bytes);
        File.Delete(Path.Combine(root, direct.RelativePath));
        await DeniedAsync(host, direct.Id, 404);
        await File.WriteAllBytesAsync(Path.Combine(root, direct.RelativePath), bytes);

        // Revoke access after the bytes were read: the final validation must discard them.
        files.AfterRead = async () =>
        {
            await using var database = isolated.CreateContext();
            await database.DocumentUserAccess.Where(access => access.DocumentId == direct.Id).ExecuteDeleteAsync();
        };
        await DeniedAsync(host, direct.Id, 404);
        files.AfterRead = null;
        var reads = files.Calls;
        await DeniedAsync(host, direct.Id, 404); // The same saved URL is not a grant.
        Assert.Equal(reads, files.Calls);

        await using (var database = isolated.CreateContext())
            await database.GroupMemberships.Where(member => member.GroupId == group.Id).ExecuteDeleteAsync();
        await DeniedAsync(host, grouped.Id, 404);
        Assert.Equal(reads, files.Calls);

        if (role == "department_head")
        {
            await using var database = isolated.CreateContext();
            await database.DepartmentSharedDocuments.Where(shared => shared.DocumentId == owned.Id).ExecuteDeleteAsync();
            await DeniedAsync(host, owned.Id, 404); // Ownership does not bypass the department boundary.
        }
        else
        {
            files.Unavailable = true;
            await DeniedAsync(host, owned.Id, 503);
            files.Unavailable = false;
        }
        Assert.Equal(0, host.Generator.Calls);
    }

    private static async Task DeniedAsync(TestHost host, Guid id, int status)
    {
        using var response = await host.SendAsync(HttpMethod.Get, Url(id));
        Assert.Equal(status, (int)response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        foreach (var forbidden in new[] { "REGISTERED_BINARY_CONTENT", "PRIVATE_REPLACED_CONTENT", "PRIVATE_UNASSIGNED", "stackTrace", "DOWNLOAD_TEST_PASSWORD" })
            Assert.DoesNotContain(forbidden, body);
        var error = (await response.Content.ReadFromJsonAsync<ApiErrorResponse>())!;
        Assert.Equal(status == 403 ? "access_denied" : status == 503 ? "service_unavailable" : "not_found", error.Code);
        Assert.Equal(host.RequestId, error.RequestId);
        Assert.Null(response.Content.Headers.ContentDisposition);
    }
    private static string Url(Guid id) => $"/api/documents/{id}/download";
    private static AppUser User(string name, string role)
    {
        var user = new AppUser { Username = name, NormalizedUsername = name.ToUpperInvariant(), Role = role };
        user.PasswordHash = new UserPasswordHasher().Hash(user, "DOWNLOAD_TEST_PASSWORD");
        return user;
    }
    private static Document Doc(Guid owner, string path, string hash) => new() { OwnerId = owner, RelativePath = path, ContentHash = hash };

    private sealed class HookedFiles : IDocumentFileReader
    {
        internal IDocumentFileReader Inner { get; set; } = null!;
        internal Func<Task>? AfterRead { get; set; }
        internal bool Unavailable { get; set; }
        internal int Calls { get; private set; }
        public async Task<DocumentFileSnapshot?> ReadAsync(string relativePath, CancellationToken token)
        {
            Calls++;
            if (Unavailable) throw new DocumentFileUnavailableException();
            var file = await Inner.ReadAsync(relativePath, token);
            if (AfterRead is not null) await AfterRead();
            return file;
        }
    }
}
