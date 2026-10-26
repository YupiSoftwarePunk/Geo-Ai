namespace doc_reader.Application.DTO.Diagnostics;

public sealed record ServiceInfoResponse(string Service, IReadOnlyList<string> Endpoints);
