using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using doc_reader.Application.DTO.Accounts;
using doc_reader.Application.DTO.Chats;
using doc_reader.Application.DTO.Errors;
using doc_reader.Application.DTO.Validation;
using doc_reader.Application.DTO.Administration;
using doc_reader.Application.DTO.Processing;
using doc_reader.Application.DTO.Documents;
using doc_reader.Application.DTO.Agents;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace doc_reader.Api.OpenApi;

internal sealed class ApiSchemaTransformer : IOpenApiSchemaTransformer
{
    private static readonly string PositiveInt64Pattern = CreatePositiveInt64Pattern();

    public Task TransformAsync(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
    {
        var type = context.JsonTypeInfo.Type;
        if (type.Namespace?.StartsWith("doc_reader.Application.DTO.", StringComparison.Ordinal) != true || schema.Properties is null)
            return Task.CompletedTask;

        if (type == typeof(SetDepartmentScopeRequest))
            schema.Not = new OpenApiSchema
            {
                Required = new HashSet<string> { "isSharedAcrossDepartments", "departmentIds" },
                Properties = new Dictionary<string, IOpenApiSchema>
                {
                    ["isSharedAcrossDepartments"] = new OpenApiSchema { Type = JsonSchemaType.Boolean, Enum = [JsonValue.Create(true)!] },
                    ["departmentIds"] = new OpenApiSchema { Type = JsonSchemaType.Array, MinItems = 1 }
                }
            };

        // MVC validates positional records through constructor parameters, not generated properties.
        var parameters = type.GetConstructors().OrderByDescending(constructor => constructor.GetParameters().Length)
            .FirstOrDefault()?.GetParameters() ?? [];
        foreach (var property in type.GetProperties())
        {
            var name = JsonNamingPolicy.CamelCase.ConvertName(property.Name);
            if (property.PropertyType == typeof(ProcessingStatus) || property.PropertyType == typeof(ProcessingStatus?))
            {
                // Keep nullable document state separate from the non-nullable job state.
                // A shared enum containing null makes the generator's nullable oneOf ambiguous.
                var nullable = Nullable.GetUnderlyingType(property.PropertyType) is not null;
                var values = new List<JsonNode> { JsonValue.Create("queued")!, JsonValue.Create("processing")!, JsonValue.Create("succeeded")!,
                    JsonValue.Create("succeeded_with_warnings")!, JsonValue.Create("failed")! };
                if (nullable) values.Add(null!);
                schema.Properties[name] = new OpenApiSchema { Type = nullable ? JsonSchemaType.String | JsonSchemaType.Null : JsonSchemaType.String, Enum = values };
                continue;
            }
            if (!schema.Properties.TryGetValue(name, out var value) || value is not OpenApiSchema propertySchema) continue;
            var parameter = parameters.FirstOrDefault(parameter => parameter.Name?.Equals(property.Name, StringComparison.OrdinalIgnoreCase) == true);
            var attributes = property.GetCustomAttributes<ValidationAttribute>().Concat(parameter?.GetCustomAttributes<ValidationAttribute>() ?? []).ToArray();
            if (parameter is { HasDefaultValue: true, DefaultValue: not null })
                propertySchema.Default = JsonSerializer.SerializeToNode(parameter.DefaultValue);

            if (attributes.OfType<RequiredAttribute>().Any())
            {
                if (parameter?.HasDefaultValue != true) (schema.Required ??= new HashSet<string>()).Add(name);
                if (propertySchema.Type.HasValue) propertySchema.Type &= ~JsonSchemaType.Null;
                if (property.PropertyType == typeof(string) && attributes.OfType<RequiredAttribute>().Any(required => !required.AllowEmptyStrings)) propertySchema.Pattern = @"\S";
            }
            foreach (var length in attributes.OfType<StringLengthAttribute>())
            {
                propertySchema.MaxLength = length.MaximumLength;
                propertySchema.MinLength = length.MinimumLength;
            }
            foreach (var expression in attributes.OfType<RegularExpressionAttribute>())
                propertySchema.Pattern = expression.Pattern.Replace(@"\A", "^", StringComparison.Ordinal)
                    .Replace(@"\z", @"(?![\s\S])", StringComparison.Ordinal);
            if (attributes.OfType<NonEmptyGuidsAttribute>().Any())
                propertySchema.Items = new OpenApiSchema
                {
                    Type = JsonSchemaType.String,
                    Format = "uuid",
                    Not = new OpenApiSchema { Enum = [JsonValue.Create(Guid.Empty.ToString())!] }
                };
            foreach (var range in attributes.OfType<RangeAttribute>())
            {
                var numeric = propertySchema.AnyOf?.OfType<OpenApiSchema>().FirstOrDefault(candidate => candidate.Type == JsonSchemaType.Integer) ?? propertySchema;
                numeric.Minimum = Convert.ToString(range.Minimum, CultureInfo.InvariantCulture);
                numeric.Maximum = Convert.ToString(range.Maximum, CultureInfo.InvariantCulture);
                if (propertySchema.Type?.HasFlag(JsonSchemaType.String) == true && range.Minimum is int minimum && range.Maximum is int maximum && minimum >= 0)
                    propertySchema.Pattern = IntegerStringPattern(minimum, maximum);
                if (propertySchema.Type?.HasFlag(JsonSchemaType.String) == true || propertySchema.AnyOf?.Count > 0)
                    propertySchema.Description = $"Число либо числовая JSON-строка, принимаемая System.Text.Json; после разбора значение должно быть от {numeric.Minimum} до {numeric.Maximum}.";
            }
            if (name == "password") { propertySchema.Format = "password"; propertySchema.WriteOnly = true; }
            if (type.Name.EndsWith("Response", StringComparison.Ordinal) && property.GetCustomAttribute<JsonIgnoreAttribute>()?.Condition != JsonIgnoreCondition.WhenWritingNull)
            {
                (schema.Required ??= new HashSet<string>()).Add(name);
                // AllowReadingFromString affects requests, but ordinary numeric response fields are written as numbers.
                var numericType = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
                if ((numericType == typeof(int) || numericType == typeof(long)) &&
                    property.GetCustomAttribute<JsonNumberHandlingAttribute>()?.Handling.HasFlag(JsonNumberHandling.WriteAsString) != true)
                {
                    if (propertySchema.Type.HasValue) propertySchema.Type &= ~JsonSchemaType.String;
                    propertySchema.Pattern = null;
                }
            }
        }

        if (type == typeof(AgentModelSettings) && schema.Properties["temperature"] is OpenApiSchema temperature)
        {
            var numeric = temperature.AnyOf?.OfType<OpenApiSchema>().FirstOrDefault(candidate => candidate.Type?.HasFlag(JsonSchemaType.Number) == true) ?? temperature;
            numeric.Minimum = "0";
            temperature.Description = "Конечная неотрицательная температура либо null; default не назначен.";
        }
        if (type == typeof(ChatMessageResponse))
        {
            schema.Properties["id"] = MessageIdSchema();
            SetEnum(schema, "role", "user", "assistant");
            SetEnum(schema, "status", "pending", "completed", "failed");
            schema.Properties["sources"].Description = "Отображаемые имена без каталогов; они не являются ID и не используются для сопоставления ссылок.";
            schema.Properties["error"].Description = "Состояние сохранённого сообщения; не заменяет контракт ошибки HTTP.";
        }
        if (type == typeof(UserResponse)) SetEnum(schema, "role", doc_reader.Domain.Authorization.SystemRoles.All.ToArray());
        if (type == typeof(DocumentLinkResponse))
        {
            schema.Properties["downloadUrl"].Description = "Относительный backend-URL по documentId с учётом PathBase. Каждый GET повторно проверяет текущие права; ссылка не является токеном доступа.";
            if (schema.Properties["downloadUrl"] is OpenApiSchema url) { url.Format = "uri-reference"; url.MinLength = 1; url.Pattern = @"^/(?!/)[^\s]*$"; }
        }
        if (type == typeof(ChatMessageResponse) || type == typeof(QueryResponse))
            schema.Properties["documentLinks"].Description = "Документы, от которых зависит ответ/контекст; для истории включают унаследованные зависимости. Не сопоставляйте с sources по индексу или имени. Без документов — [].";
        if (type == typeof(ApiErrorResponse))
        {
            schema.Properties["code"].Description = "Стабильный машинный код; каталог: Errors/README.md. title предназначен для отображения.";
            schema.Properties["requestId"].Description = "Совпадает с заголовком ответа X-Request-ID.";
        }
        return Task.CompletedTask;
    }

    internal static OpenApiSchema MessageIdSchema() => new()
    {
        Type = JsonSchemaType.String,
        MinLength = 1,
        MaxLength = 19,
        Pattern = PositiveInt64Pattern,
        Description = "Положительный Int64 от 1 до 9223372036854775807 в десятичной записи без ведущих нулей. Всегда строка; не преобразуйте в JavaScript Number."
    };

    private static void SetEnum(OpenApiSchema schema, string property, params string[] values)
    {
        if (schema.Properties![property] is OpenApiSchema target)
            target.Enum = values.Select(value => (JsonNode)JsonValue.Create(value)!).ToList();
    }

    private static string CreatePositiveInt64Pattern()
    {
        var maximum = long.MaxValue.ToString(CultureInfo.InvariantCulture);
        var alternatives = new List<string> { "[1-9][0-9]{0,17}", maximum };
        for (var position = 0; position < maximum.Length; position++)
        {
            var minimumDigit = position == 0 ? 1 : 0;
            var upperDigit = maximum[position] - '0' - 1;
            if (upperDigit < minimumDigit) continue;
            alternatives.Add(maximum[..position] + $"[{minimumDigit}-{upperDigit}][0-9]{{{maximum.Length - position - 1}}}");
        }
        // Unlike $, this end assertion also rejects a trailing newline in JSON strings.
        return "^(?:" + string.Join("|", alternatives) + @")(?![\s\S])";
    }

    private static string IntegerStringPattern(int minimum, int maximum)
    {
        // JSON number handling accepts + and leading zeros inside strings. Range validation still applies.
        var alternatives = new List<string>();
        for (var length = minimum.ToString(CultureInfo.InvariantCulture).Length; length <= maximum.ToString(CultureInfo.InvariantCulture).Length; length++)
            Visit("", length);
        return @"^\+?0*(?:" + string.Join("|", alternatives) + @")(?![\s\S])";

        void Visit(string prefix, int remaining)
        {
            var factor = (long)Math.Pow(10, remaining);
            var lower = prefix.Length == 0 ? 0 : long.Parse(prefix, CultureInfo.InvariantCulture) * factor;
            var upper = lower + factor - 1;
            if (upper < minimum || lower > maximum) return;
            if (prefix.Length > 0 && lower >= minimum && upper <= maximum)
            {
                alternatives.Add(prefix + (remaining == 0 ? "" : $"[0-9]{{{remaining}}}"));
                return;
            }
            if (remaining == 0) return;
            for (var digit = prefix.Length == 0 && remaining > 1 ? 1 : 0; digit <= 9; digit++)
                Visit(prefix + digit.ToString(CultureInfo.InvariantCulture), remaining - 1);
        }
    }
}
