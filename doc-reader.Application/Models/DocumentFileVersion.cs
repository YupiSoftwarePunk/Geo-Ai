namespace doc_reader.Application.Models;

public sealed class DocumentFileVersion
{
    public string ContentHash { get; set; } = "";
    public long SizeBytes { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}
