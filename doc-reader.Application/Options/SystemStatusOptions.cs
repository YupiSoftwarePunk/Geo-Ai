namespace doc_reader.Application.Options;

// Uses the existing health-probe timeout for the complete administrative snapshot.
public sealed record SystemStatusOptions(TimeSpan Timeout);
