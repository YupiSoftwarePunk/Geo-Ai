using doc_reader.Infrastructure.Hosting;
using Xunit;

namespace doc_reader.Tests;

public sealed class AuditRetentionOptionsTests
{
    [Fact]
    public void RetentionIsDisabledUntilAllPositiveValuesAreExplicitlyConfigured()
    {
        var disabled = new AuditRetentionOptions(null, null, null, null);
        disabled.Validate(); Assert.False(disabled.Enabled);
        Assert.Throws<ArgumentException>(() => new AuditRetentionOptions(30, null, 1, "Host=localhost").Validate());
        Assert.Throws<ArgumentException>(() => new AuditRetentionOptions(30, 1, 0, "Host=localhost").Validate());
        Assert.Throws<ArgumentException>(() => new AuditRetentionOptions(30, int.MaxValue, 1, "Host=localhost").Validate());
        var enabled = new AuditRetentionOptions(30, 60, 10, "Password=SYNTHETIC_SECRET"); enabled.Validate(); Assert.True(enabled.Enabled); Assert.DoesNotContain("SYNTHETIC_SECRET", enabled.ToString());
    }
}
