namespace doc_reader.Application.Options;

// Limits are set by the operator; missing values disable export.
public sealed record ChatExportLimits(int? MaxMessages, int? MaxUtf8Bytes);
