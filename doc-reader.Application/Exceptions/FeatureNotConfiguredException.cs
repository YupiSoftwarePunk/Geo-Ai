namespace doc_reader.Application.Exceptions;

/// <summary>A bounded operation is unavailable until its operational limits are configured.</summary>
public sealed class FeatureNotConfiguredException : Exception
{
    public FeatureNotConfiguredException() : base("Required operational limits are not configured.") { }
}
