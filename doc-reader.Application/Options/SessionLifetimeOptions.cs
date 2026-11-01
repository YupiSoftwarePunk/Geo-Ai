namespace doc_reader.Application.Options;

public sealed record SessionLifetimeOptions(TimeSpan Lifetime)
{
    public static SessionLifetimeOptions Default { get; } = new(TimeSpan.FromHours(8));
}
