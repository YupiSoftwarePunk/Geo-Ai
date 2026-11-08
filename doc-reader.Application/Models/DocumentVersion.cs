namespace doc_reader.Application.Models;

// A citation's file and extraction version. Null extraction key represents legacy data.
public sealed record DocumentVersion(string ContentHash, string? ExtractionKey);
