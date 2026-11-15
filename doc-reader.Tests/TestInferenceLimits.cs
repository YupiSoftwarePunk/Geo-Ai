using doc_reader.Infrastructure.Configuration;

namespace doc_reader.Tests;

// Synthetic capacity for tests, not a production recommendation.
internal static class TestInferenceLimits
{
    internal static BackendOptions WithIndexing(BackendOptions options) => options with
    {
        InferenceRequests = options.InferenceRequests with
        {
            MaxConcurrentRequests = Math.Max(2, options.InferenceRequests.MaxConcurrentRequests),
            MaxConcurrentIndexingRequests = 1
        }
    };
}
