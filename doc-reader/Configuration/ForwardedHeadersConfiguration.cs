using Microsoft.AspNetCore.HttpOverrides;
using doc_reader.Infrastructure.Configuration;

namespace doc_reader.Api.Configuration;

public static class ForwardedHeadersConfiguration
{
    public static IServiceCollection AddBackendForwardedHeaders(this IServiceCollection services, IConfiguration configuration)
    {
        var networks = configuration["TRUSTED_PROXY_NETWORKS"];
        if (string.IsNullOrWhiteSpace(networks)) return services;
        var entries = networks.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (entries.Length == 0 || entries.Any(entry => !System.Net.IPNetwork.TryParse(entry, out _)))
            throw new ApplicationConfigurationException("TRUSTED_PROXY_NETWORKS must contain a comma-separated list of valid IP networks in CIDR notation.");
        var parsed = entries.Select(System.Net.IPNetwork.Parse).ToArray();
        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.ForwardLimit = 1;
            options.RequireHeaderSymmetry = true;
            options.KnownProxies.Clear();
            options.KnownIPNetworks.Clear();
            foreach (var network in parsed) options.KnownIPNetworks.Add(network);
        });
        return services;
    }
}
