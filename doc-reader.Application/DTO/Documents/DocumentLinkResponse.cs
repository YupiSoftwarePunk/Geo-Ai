namespace doc_reader.Application.DTO.Documents;

public sealed record DocumentLinkResponse(Guid DocumentId, string FileName)
{
    // HTTP links are assigned by the API adapter, never taken from model output or stored source strings.
    [System.ComponentModel.DataAnnotations.Required]
    public string DownloadUrl { get; init; } = "";
}
