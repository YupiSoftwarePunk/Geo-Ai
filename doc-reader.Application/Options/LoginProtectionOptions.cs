namespace doc_reader.Application.Options;

public sealed record LoginProtectionOptions(int MaxFailedAttempts, TimeSpan LockoutDuration, int RatePermitLimit, TimeSpan RateWindow)
{
    public static LoginProtectionOptions Default { get; } = new(5, TimeSpan.FromMinutes(5), 20, TimeSpan.FromMinutes(1));
}
