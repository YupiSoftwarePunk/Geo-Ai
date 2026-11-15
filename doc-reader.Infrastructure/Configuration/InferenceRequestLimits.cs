namespace doc_reader.Infrastructure.Configuration;

public sealed record InferenceRequestLimits(int MaxConcurrentRequests, int QueueCapacity, TimeSpan QueueTimeout, TimeSpan RequestTimeout)
{
    // Null preserves the existing unpartitioned pool; configure explicitly to reserve interactive capacity.
    public int? MaxConcurrentIndexingRequests { get; init; }
    // Approved laptop starting profile, not an SLA or a production capacity claim.
    public static InferenceRequestLimits Default { get; } = new(1, 4, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(600));

    public static InferenceRequestLimits Read(IConfiguration configuration)
    {
        var result = new InferenceRequestLimits(
            ConfigurationValue.Integer(configuration, "INFERENCE_MAX_CONCURRENT_REQUESTS", Default.MaxConcurrentRequests, 1),
            ConfigurationValue.Integer(configuration, "INFERENCE_QUEUE_CAPACITY", Default.QueueCapacity, 0),
            TimeSpan.FromSeconds(ConfigurationValue.Integer(configuration, "INFERENCE_QUEUE_TIMEOUT_SECONDS", (int)Default.QueueTimeout.TotalSeconds, 1, int.MaxValue / 1000)),
            TimeSpan.FromSeconds(ConfigurationValue.Integer(configuration, "INFERENCE_DEADLINE_SECONDS", (int)Default.RequestTimeout.TotalSeconds, 1, int.MaxValue / 1000)))
        {
            MaxConcurrentIndexingRequests = ConfigurationValue.OptionalPositiveInteger(configuration, "INFERENCE_MAX_CONCURRENT_INDEXING_REQUESTS")
        };
        result.Validate();
        return result;
    }

    internal void Validate()
    {
        if (MaxConcurrentRequests < 1 || QueueCapacity < 0 || QueueTimeout <= TimeSpan.Zero ||
            RequestTimeout <= TimeSpan.Zero || QueueTimeout > RequestTimeout || RequestTimeout.TotalMilliseconds > uint.MaxValue - 1)
            throw ConfigurationValue.Error("INFERENCE_MAX_CONCURRENT_REQUESTS/INFERENCE_QUEUE_CAPACITY/INFERENCE_QUEUE_TIMEOUT_SECONDS/INFERENCE_DEADLINE_SECONDS",
                "must define positive concurrency and finite time limits, nonnegative queue capacity, and queue timeout no greater than deadline");
        if (MaxConcurrentIndexingRequests is <= 0 || MaxConcurrentIndexingRequests >= MaxConcurrentRequests)
            throw ConfigurationValue.Error("INFERENCE_MAX_CONCURRENT_INDEXING_REQUESTS",
                "must be positive and lower than INFERENCE_MAX_CONCURRENT_REQUESTS to reserve interactive capacity");
    }
}
