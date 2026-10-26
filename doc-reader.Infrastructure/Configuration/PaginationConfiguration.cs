using doc_reader.Application.Options;

namespace doc_reader.Infrastructure.Configuration;

public static class PaginationConfiguration
{
    public static PaginationOptions Read(IConfiguration configuration)
    {
        var maximum = ConfigurationValue.Integer(configuration, "API_MAX_PAGE_SIZE", PaginationOptions.Default.MaxPageSize, 1, int.MaxValue - 1);
        var defaultSize = ConfigurationValue.Integer(configuration, "API_DEFAULT_PAGE_SIZE", PaginationOptions.Default.DefaultPageSize, 1, int.MaxValue - 1);
        if (defaultSize > maximum)
            throw ConfigurationValue.Error("API_DEFAULT_PAGE_SIZE", "must not exceed API_MAX_PAGE_SIZE");
        return new(defaultSize, maximum);
    }
}
