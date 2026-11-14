using Microsoft.OpenApi;

namespace doc_reader.Api.OpenApi;

public static class OpenApiConfiguration
{
    private const string DocumentName = "v1";

    public static IServiceCollection AddBackendOpenApi(this IServiceCollection services)
    {
        foreach (var documentName in new[] { DocumentName, "fixtures" })
            services.AddOpenApi(documentName, options =>
            {
                options.ShouldInclude = description => documentName == "fixtures" ? description.GroupName == "fixtures" : description.GroupName != "fixtures";
                options.OpenApiVersion = OpenApiSpecVersion.OpenApi3_1;
                options.AddSchemaTransformer<ApiSchemaTransformer>();
                options.AddOperationTransformer<ApiOperationTransformer>();
                options.AddDocumentTransformer((document, _, _) =>
                {
                    document.Info = new OpenApiInfo
                    {
                        Title = "Geo-AI backend HTTP API",
                        Version = documentName,
                        Description = (documentName == "fixtures" ? "Зарегистрированные заглушки, бизнес-логика НЕ РЕАЛИЗОВАНА. API_FIXTURES_ENABLED=true включает синтетические ответы без сохранения данных; иначе 501/not_implemented. " : "Только реализованные HTTP-маршруты. ") + "Cookie-аутентификация; изменяющие запросы требуют CSRF-токен и соответствующую cookie. " +
                            "Обычный чат возвращает JSON после генерации или NDJSON при Accept: application/x-ndjson; агентный чат возвращает JSON. SSE не используется. " +
                            "Ошибки: application/problem+json, стабильный code и requestId, совпадающий с X-Request-ID. " +
                            "Неизвестный маршрут возвращает 404/not_found, неподдерживаемый метод — 405/method_not_allowed после проверки доступа и CSRF. " +
                            "Списки возвращают JSON-массивы; параметры и заголовки пагинации описаны у операций."
                    };
                    // Relative URL keeps the contract independent of a local port or deployment host.
                    document.Servers = [new OpenApiServer { Url = "/" }];
                    document.Components ??= new OpenApiComponents();
                    document.Components.SecuritySchemes = new Dictionary<string, IOpenApiSecurityScheme>
                    {
                        [ApiOperationTransformer.SessionScheme] = new OpenApiSecurityScheme
                        {
                            Type = SecuritySchemeType.ApiKey,
                            In = ParameterLocation.Cookie,
                            Name = "doc-reader.session",
                            Description = "HttpOnly cookie из POST /api/auth/login; браузер отправляет её с credentials: include."
                        },
                        [ApiOperationTransformer.CsrfScheme] = new OpenApiSecurityScheme
                        {
                            Type = SecuritySchemeType.ApiKey,
                            In = ParameterLocation.Header,
                            Name = "X-CSRF-TOKEN",
                            Description = "token из GET /api/auth/csrf и cookie doc-reader.csrf из того же ответа. " +
                                "После входа получите новый токен для текущей сессии. Заголовок и cookie нужны вместе, в том числе для login."
                        },
                        [ApiOperationTransformer.CsrfCookieScheme] = new OpenApiSecurityScheme
                        {
                            Type = SecuritySchemeType.ApiKey,
                            In = ParameterLocation.Cookie,
                            Name = "doc-reader.csrf",
                            Description = "HttpOnly cookie из GET /api/auth/csrf; отправляется вместе с X-CSRF-TOKEN."
                        }
                    };
                    return Task.CompletedTask;
                });
            });
        return services;
    }

    public static void MapBackendOpenApi(this IEndpointRouteBuilder endpoints) =>
        // Unknown versions use the application's usual routing/error pipeline instead of the generator's text error.
        endpoints.MapOpenApi($"/openapi/{{documentName:regex((?-i:^({DocumentName}|fixtures)\\z))}}.json").AllowAnonymous();
}
