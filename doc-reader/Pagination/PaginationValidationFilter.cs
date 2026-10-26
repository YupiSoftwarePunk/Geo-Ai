using doc_reader.Api.Errors;
using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.Options;
using Microsoft.AspNetCore.Mvc.Filters;

namespace doc_reader.Api.Pagination;

public sealed class PaginationValidationFilter(PaginationOptions options) : IActionFilter
{
    public void OnActionExecuting(ActionExecutingContext context)
    {
        foreach (var page in context.ActionArguments.Values.OfType<PageRequest>())
        {
            var errors = new Dictionary<string, string[]>();
            var limit = page.Limit ?? options.DefaultPageSize;
            if (limit < 1 || limit > options.MaxPageSize)
                errors["limit"] = [$"Размер страницы должен быть от 1 до {options.MaxPageSize}."];
            if (page is ListPageRequest list && list.Offset > int.MaxValue - limit)
                errors["offset"] = ["Смещение страницы выходит за поддерживаемый диапазон."];
            var fields = page is ListPageRequest ? new[] { "limit", "offset" } : new[] { "limit", "beforeMessageId" };
            foreach (var field in fields)
                if (context.HttpContext.Request.Query.TryGetValue(field, out var values) && (values.Count != 1 || string.IsNullOrWhiteSpace(values[0])))
                    errors[field] = ["Параметр должен быть передан один раз."];
            if (errors.Count > 0)
                context.Result = ApiErrors.ToResult(context.HttpContext, ApiErrors.ValidationFailed, errors);
        }
    }

    public void OnActionExecuted(ActionExecutedContext context) { }
}
