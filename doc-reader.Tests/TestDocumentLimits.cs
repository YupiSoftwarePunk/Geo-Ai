using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Administration;

namespace doc_reader.Tests;

// A synthetic fixture bound, not a production recommendation.
internal sealed class TestDocumentLimits : IRuntimeSettings
{
    internal static IRuntimeSettings Settings { get; } = new TestDocumentLimits();
    public Task<SystemSettingsResponse> ReadAsync(CancellationToken token) => Task.FromResult(new SystemSettingsResponse(100_000_000, null, null));
}
