using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using doc_reader.Api.Fixtures;
using doc_reader.Application.DTO.Errors;
using doc_reader.Api.Configuration;
using doc_reader.Infrastructure.Configuration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Xunit;
using TestHost = doc_reader.Tests.ApiErrorHttpTests.TestHost;

namespace doc_reader.Tests;

public sealed class HttpAccessBoundaryTests
{
    private static readonly string[] Roles = ["user", "department_head", "knowledge_admin", "admin", "auditor"];
    private static readonly Dictionary<string, string[]> PolicyRoles = new()
    {
        ["chats.use_own"] = Roles[..4],
        ["agents.use_assigned"] = Roles[..4],
        ["documents.read_assigned"] = Roles[..4],
        ["users.manage"] = ["admin"],
        ["agents.manage"] = ["admin"],
        ["settings.manage"] = ["admin"],
        ["knowledge.manage_assigned"] = ["knowledge_admin", "admin"],
        ["audit.read_assigned"] = ["admin", "auditor"]
    };

    [Fact]
    public async Task EveryControllerOperationHasExplicitAccessAndIsListedInTheMap()
    {
        await using var host = await TestHost.StartAsync();
        var rows = Operations(host).Select(operation => MapRow(operation)).Order(StringComparer.Ordinal).ToArray();
        var map = "# BE-06: карта HTTP-доступа\n\n" +
            "Текущий срез BE-06. Роль ограничивает действие; объектные проверки перечислены отдельно. " +
            "Фикстуры возвращают только синтетические данные и не доказывают объектную авторизацию. " +
            "Все изменяющие операции требуют CSRF. При AUTH_REQUIRE_HTTPS=true защищённые операции и auth требуют HTTPS.\n\n" +
            "| Метод | Маршрут | Статус | Роли | Объектная граница |\n|---|---|---|---|---|\n" + string.Join('\n', rows) + "\n\n" +
            "Обе схемы /openapi/v1.json и /openapi/fixtures.json публичны, доступны по HTTP и не читают содержимое ресурсов. " +
            "Health и корень сервиса также публичны; csrf/login публичны только в смысле отсутствия сессии. " +
            "Неизвестные маршруты защищает fallback: без сессии 401, с сессией 404.\n";
        // Generated artifact makes a route/policy change reviewable alongside the committed map.
        var output = Path.Combine(AppContext.BaseDirectory, "HttpAccess.generated.md");
        await File.WriteAllTextAsync(output, map);
        var reference = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "HttpAccess.md"));
        Assert.Equal(reference.Replace("\r\n", "\n"), map);
    }

    [Fact]
    public async Task EveryProtectedControllerOperationRejectsAnonymousRequestsBeforeTheAction()
    {
        await using var host = await EnabledHost();
        foreach (var operation in Operations(host).Where(operation => !IsPublic(operation.Endpoint)))
        {
            using var response = await host.SendAsync(new HttpMethod(operation.Method), ConcretePath(operation.Path), csrf: false);
            await AssertDenied(response, HttpStatusCode.Unauthorized, "authentication_required");
            Assert.False(response.Headers.Contains("X-API-Implementation"));
        }
        Assert.Equal(0, host.Generator.Calls);
        Assert.Empty(host.State.Chats);
    }

    [Fact]
    public async Task EveryUnsafeControllerOperationRequiresCsrfEvenWhenFixturesAreEnabled()
    {
        await using var host = await EnabledHost();
        await host.LoginAsync();
        foreach (var operation in Operations(host).Where(operation => operation.Method is not ("GET" or "HEAD" or "OPTIONS")))
        {
            using var response = await host.SendAsync(new HttpMethod(operation.Method), ConcretePath(operation.Path), csrf: false);
            await AssertDenied(response, HttpStatusCode.BadRequest, "invalid_csrf_token");
            Assert.False(response.Headers.Contains("X-API-Implementation"));
        }
        Assert.Single(host.State.Sessions);
        Assert.Single(host.State.AuthenticationEvents);
        Assert.Empty(host.State.Chats);
        Assert.Equal(0, host.Generator.Calls);
    }

    [Fact]
    public async Task UnknownRoutesRemainBehindFallbackAuthorization()
    {
        await using var host = await EnabledHost();
        using var anonymous = await host.SendAsync(HttpMethod.Get, "/api/no-such-resource");
        await AssertDenied(anonymous, HttpStatusCode.Unauthorized, "authentication_required");
        await host.LoginAsync();
        using var authenticated = await host.SendAsync(HttpMethod.Get, "/api/no-such-resource");
        await AssertDenied(authenticated, HttpStatusCode.NotFound, "not_found");
    }

    [Theory]
    [InlineData("user")]
    [InlineData("department_head")]
    [InlineData("knowledge_admin")]
    [InlineData("admin")]
    [InlineData("auditor")]
    public async Task EveryRoleForbiddenOperationRejectsBeforeCsrfValidationOrAction(string role)
    {
        await using var host = await EnabledHost();
        await host.LoginAsync(role);
        foreach (var operation in Operations(host).Where(operation => !IsPublic(operation.Endpoint) && !Allowed(operation.Endpoint, role)))
        {
            using var response = await host.SendAsync(new HttpMethod(operation.Method), ConcretePath(operation.Path), csrf: false);
            await AssertDenied(response, HttpStatusCode.Forbidden, "access_denied");
            Assert.False(response.Headers.Contains("X-API-Implementation"));
        }
        Assert.Equal(0, host.Generator.Calls);
        Assert.Empty(host.State.Chats);
    }

    [Fact]
    public async Task RequiredHttpsRejectsAllProtectedOperationsEvenWithAValidCookieAndSpoofedHeaders()
    {
        await using var host = await EnabledHost(requireHttps: true);
        await host.LoginAsync();
        var session = host.State.Sessions.Single().Id;
        foreach (var operation in Operations(host).Where(operation => !IsPublic(operation.Endpoint) || operation.Action.ControllerName == "Auth"))
        {
            using var request = new HttpRequestMessage(new HttpMethod(operation.Method), "http://localhost" + ConcretePath(operation.Path));
            request.Headers.Add("X-Forwarded-Proto", "https");
            request.Headers.Add("X-Forwarded-For", "192.0.2.5");
            // Deliberately replay a valid secure cookie over HTTP: a raw client ignores browser cookie policy.
            request.Headers.Add("Cookie", host.CookieHeader);
            using var response = await host.Client.SendAsync(request);
            await AssertDenied(response, HttpStatusCode.Forbidden, "access_denied");
            Assert.False(response.Headers.Contains("Set-Cookie"));
            Assert.False(response.Headers.Contains("X-API-Implementation"));
        }
        Assert.Equal(session, Assert.Single(host.State.Sessions).Id);
        Assert.Single(host.State.AuthenticationEvents);
        Assert.Equal(0, host.Generator.Calls);
        using var schema = await host.Client.GetAsync("http://localhost/openapi/fixtures.json");
        Assert.Equal(HttpStatusCode.OK, schema.StatusCode);
        using var health = await host.Client.GetAsync("http://localhost/health/live");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
    }

    [Theory]
    [InlineData(null, "192.0.2.10", "https", "192.0.2.20", 403)]
    [InlineData("10.0.0.0/24", "192.0.2.10", "https", "192.0.2.20", 403)]
    [InlineData("10.0.0.0/24", "127.0.0.1", "https", "192.0.2.20", 403)]
    [InlineData("10.0.0.0/24", "10.0.0.10", "https", "192.0.2.20", 200)]
    [InlineData("10.0.0.0/24", "10.0.0.10", "http", "192.0.2.20", 403)]
    [InlineData("10.0.0.0/24", "10.0.0.10", "https", null, 403)]
    [InlineData("10.0.0.0/24", "10.0.0.10", "https, http", "192.0.2.20, 192.0.2.21", 403)]
    [InlineData("10.0.0.0/24", "10.0.0.10", "https", "192.0.2.20, 192.0.2.21", 403)]
    public async Task OnlyTheConfiguredImmediateProxyCanSupplyHttps(string? networks, string peer, string proto, string? forwardedFor, int status)
    {
        await using var host = await TestHost.StartAsync(requireHttps: true, trustedProxyNetworks: networks);
        var server = (TestServer)host.Services.GetRequiredService<IServer>();
        var context = await server.SendAsync(context =>
        {
            context.Connection.RemoteIpAddress = IPAddress.Parse(peer);
            context.Request.Scheme = "http";
            context.Request.Method = "GET";
            context.Request.Path = "/api/auth/csrf";
            context.Request.Headers["X-Forwarded-Proto"] = proto;
            if (forwardedFor is not null) context.Request.Headers["X-Forwarded-For"] = forwardedFor;
        });
        Assert.Equal(status, context.Response.StatusCode);
        Assert.Equal(status == 200 ? "https" : "http", context.Request.Scheme);
        Assert.Empty(host.State.Sessions);
    }

    [Theory]
    [InlineData(", ,")]
    [InlineData("PROXY_SECRET_SENTINEL")]
    [InlineData("10.0.0.0/24, PROXY_SECRET_SENTINEL")]
    public void InvalidProxyConfigurationCannotSilentlyTrustEveryAddressOrExposeValues(string networks)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["TRUSTED_PROXY_NETWORKS"] = networks }).Build();
        var exception = Assert.Throws<ApplicationConfigurationException>(() => new ServiceCollection().AddBackendForwardedHeaders(configuration));
        Assert.Contains("TRUSTED_PROXY_NETWORKS", exception.Message);
        Assert.DoesNotContain(networks, exception.Message);
        Assert.DoesNotContain("PROXY_SECRET_SENTINEL", exception.ToString());
        Assert.Null(exception.InnerException);
    }

    private static Task<TestHost> EnabledHost(bool requireHttps = false) => TestHost.StartAsync(requireHttps: requireHttps,
        configureServices: services => services.AddSingleton(new ApiFixtureOptions(true)));

    private static IEnumerable<Operation> Operations(TestHost host) => host.Services.GetRequiredService<EndpointDataSource>().Endpoints
        .OfType<RouteEndpoint>().Where(endpoint => endpoint.Metadata.GetMetadata<ControllerActionDescriptor>() is not null)
        .SelectMany(endpoint => endpoint.Metadata.GetRequiredMetadata<HttpMethodMetadata>().HttpMethods.Select(method =>
            new Operation(method, "/" + endpoint.RoutePattern.RawText!.TrimStart('/'), endpoint,
                endpoint.Metadata.GetRequiredMetadata<ControllerActionDescriptor>())));

    private static bool IsPublic(Endpoint endpoint) => endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null;
    private static bool Allowed(Endpoint endpoint, string role) => endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().All(data =>
        (string.IsNullOrEmpty(data.Policy) || PolicyRoles[data.Policy].Contains(role)) &&
        (string.IsNullOrEmpty(data.Roles) || data.Roles.Split(',').Contains(role)));
    private static string ConcretePath(string path) => Regex.Replace(path, "\\{[^}]+\\}", "10000000-0000-0000-0000-000000000001");

    private static string MapRow(Operation operation)
    {
        var isPublic = IsPublic(operation.Endpoint);
        if (isPublic) Assert.Contains(operation.Action.ControllerName + "." + operation.Action.ActionName,
            new[] { "Auth.Csrf", "Auth.Login", "Health.Live", "Health.Ready", "Service.Get" });
        else Assert.NotEmpty(operation.Endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>());
        var fixture = operation.Endpoint.Metadata.GetMetadata<FixtureEndpointAttribute>() is not null;
        var boundary = fixture ? "Объект не проверяется; синтетическая фикстура" : operation.Action.ControllerName switch
        {
            "Auth" => "Учётная запись / действующая сессия",
            "Health" or "Service" => "Нет пользовательского содержимого",
            "Chats" when operation.Action.ActionName == "SendMessage" => "Владелец; живая сессия/роль и документы истории/поиска повторно проверяются перед моделью и выдачей",
            "Chats" => "Владелец; документы истории проверяются отдельно",
            "Users" => "Admin; история только своя, документы истории проверяются отдельно",
            "Query" => "Живая сессия/роль и актуальные права документов до/после поиска и генерации",
            "Agents" => "Последняя активная версия, актуальный ACL и подразделения; фильтрация до пагинации",
            "AgentChats" when operation.Action.ActionName == "Create" => "Создание для текущего пользователя: ACL и область активного агента; атомарная привязка версии",
            "AgentChats" => "Владелец и актуальные ACL/подразделения агента; экспорт дополнительно проверяет документы всей истории",
            "AgentMessages" => "Владелец, живая сессия/роль, текущий ACL/область агента, закреплённая версия и её источники; повторная проверка документов",
            "GeologicalDrafts" => "Владелец диалога, действующее назначение агента и ACL выбранных документов; версия и права повторно проверяются; расчёт требует разрешённый инструмент",
            "AgentTools" => "Владелец, живая сессия и актуальное назначение агента; разрешённый инструмент в закреплённой и текущей версии; подтверждение пользователя",
            "Documents" when operation.Action.ActionName is "Download" or "DownloadVersion" => "ACL / владение, включённость и подразделения до/после чтения; хэш снимка файла",
            "Documents" => "Актуальный ACL / владение, включённый документ, границы подразделений; фильтрация до пагинации",
            "AdminUsers" or "AdminGroups" or "AdminDepartments" => "Admin; валидация объектов и атомарный аудит",
            "AdminRoles" => "Admin; чтение справочника ролей без изменения полномочий",
            "AdminSettings" => "Только admin; актуальная роль, singleton настроек, атомарное сохранение и аудит",
            "AdminStatus" => "Только admin; повторная проверка роли, безопасные health-статусы и реальные счётчики очереди",
            "AdminDocumentFiles" => "Admin; только метаданные файлов внутри DOCUMENT_ROOT; непрозрачные ссылки не предоставляют право чтения",
            "AdminAgents" => "Admin; версия принадлежит указанному агенту; изменения с аудитом, удаление только без диалогов",
            "AdminKnowledgeSources" => "Роль и текущий ACL до пагинации; метаданные не меняют назначения; создание/ACL/удаление только admin; аудит изменений",
            "Jobs" or "AdminJobs" => "Admin/knowledge_admin и актуальный ACL источника; текущая связь документа; фильтрация до пагинации; постановка/повтор с аудитом",
            "AuditEvents" => "Текущий ACL события до пагинации; авторство/admin не дают чтение; изменение назначений только admin",
            "AdminDocuments" when operation.Action.ActionName is "List" or "Get" => "Метаданные: admin все документы; knowledge_admin все источники документа назначены; содержимое проверяется отдельно",
            "AdminDocuments" when operation.Action.ActionName is "Status" or "Versions" or "Retry" => "Admin / knowledge_admin всех источников; задания доступны при назначении источника",
            "AdminDocuments" when operation.Action.ActionName == "Register" => "Admin; защищённый выбор файла, снимок содержимого, атомарные документ/фрагменты/ACL/источники и аудит",
            "AdminDocuments" when operation.Action.ActionName == "SetEnabled" => "Admin любой документ; knowledge_admin все текущие источники назначены; роль/членство/ACL и связи проверяются под блокировками; атомарный аудит",
            "AdminDocuments" when operation.Action.ActionName == "SetSources" => "Только admin; полная замена связей, проверка FK, блокировка документа, версия доступа и атомарный аудит",
            "AdminDocuments" when operation.Action.ActionName == "SetVersionFamily" => "Только admin; блокировка документа, версия доступа и атомарный аудит",
            "AdminDocuments" when operation.Action.ActionName is "Refresh" or "RemoveIndex" or "ClearIndex" or "DeleteSource" => "Admin / knowledge_admin всех источников; refresh требует назначения выбранного источника; версия документа, worker и индекс проверяют актуальные права",
            "AdminDocuments" => "Изменение ACL только admin; валидация объектов и аудит",
            _ => throw new InvalidOperationException("Describe the object boundary for " + operation.Action.ControllerName)
        };
        return $"| {operation.Method} | `{operation.Path}` | {(fixture ? "fixture" : "real")} | {(isPublic ? "Без сессии" : string.Join(", ", Roles.Where(role => Allowed(operation.Endpoint, role))))} | {boundary} |";
    }

    private static async Task AssertDenied(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<ApiErrorResponse>();
        Assert.Equal(code, error!.Code);
        Assert.Equal(response.Headers.GetValues("X-Request-ID").Single(), error.RequestId);
        Assert.True(response.Headers.CacheControl!.NoStore);
    }

    private sealed record Operation(string Method, string Path, RouteEndpoint Endpoint, ControllerActionDescriptor Action);
}
