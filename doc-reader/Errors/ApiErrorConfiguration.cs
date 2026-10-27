using System.Text.Json;
using Microsoft.AspNetCore.Mvc;

namespace doc_reader.Api.Errors;

public static class ApiErrorConfiguration
{
    public static IMvcBuilder AddApiErrors(this IMvcBuilder mvc) => mvc.ConfigureApiBehaviorOptions(options =>
    {
        options.SuppressMapClientErrors = true;
        options.InvalidModelStateResponseFactory = context =>
        {
            // Never return ModelState error/exception messages: binders may quote submitted values.
            var allowedFields = context.ActionDescriptor.Parameters.Select(parameter => parameter.Name)
                .Concat(context.ActionDescriptor.Parameters
                    .Where(parameter => parameter.ParameterType.Namespace?.StartsWith("doc_reader.Application.DTO") == true)
                    .SelectMany(parameter => parameter.ParameterType.GetProperties().Select(property => property.Name)))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToDictionary(field => field, JsonNamingPolicy.CamelCase.ConvertName, StringComparer.OrdinalIgnoreCase);
            var errors = context.ModelState.Where(entry => entry.Value?.Errors.Count > 0)
                .Select(entry => entry.Key.Split('.').Last())
                .Select(field => allowedFields.TryGetValue(field, out var canonical) ? canonical : "body")
                .Distinct(StringComparer.Ordinal)
                .ToDictionary(field => field, _ => new[] { "Недопустимое значение поля." });
            return ApiErrors.ToResult(context.HttpContext, ApiErrors.ValidationFailed, errors);
        };
    });
}
