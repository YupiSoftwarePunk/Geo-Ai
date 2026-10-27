using System.Globalization;
using doc_reader.Application.Models;

namespace doc_reader.Api.Pagination;

public static class PaginationHeaders
{
    public static void SetPage<T>(this HttpResponse response, PageResult<T> page)
    {
        response.Headers["X-Page-Limit"] = page.Limit.ToString(CultureInfo.InvariantCulture);
        response.Headers["X-Has-More"] = page.HasMore ? "true" : "false";
        if (page.NextOffset.HasValue) response.Headers["X-Next-Offset"] = page.NextOffset.Value.ToString(CultureInfo.InvariantCulture);
        if (page.NextCursor is not null) response.Headers["X-Next-Cursor"] = page.NextCursor;
    }
}
