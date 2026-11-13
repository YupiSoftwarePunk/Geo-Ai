namespace doc_reader.Domain.Entities;

public sealed class Document
{
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [System.Text.Json.Serialization.JsonIgnore]
    public byte[]? OriginalBytes { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OwnerId { get; set; }
    public string RelativePath { get; set; } = "";
    public string ContentHash { get; set; } = "";
    // Optional explicit grouping supplied by an administrator; never inferred from filenames.
    public Guid? VersionFamilyId { get; set; }
    public string? FileName { get; set; }
    public string? MediaType { get; set; }
    public long? SizeBytes { get; set; }
    public DateTime? ModifiedAtUtc { get; set; }
    public string? ExtractionKey { get; set; }
    public DocumentExtractionMetadata? Extraction { get; set; }
    // Internal extracted snapshot; access is governed by the parent document ACL.
    [System.Text.Json.Serialization.JsonIgnore]
    public string? SpreadsheetData { get; set; }
    public bool IsEnabled { get; set; } = true;
    public long AccessVersion { get; set; } = 1;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public ICollection<DocumentUserAccess> Users { get; set; } = new List<DocumentUserAccess>();
    public ICollection<DocumentGroupAccess> Groups { get; set; } = new List<DocumentGroupAccess>();
    public ICollection<DocumentFragment> Fragments { get; set; } = new List<DocumentFragment>();
    public ICollection<DocumentKnowledgeSource> KnowledgeSources { get; set; } = new List<DocumentKnowledgeSource>();
}

public sealed class DocumentKnowledgeSource
{
    public Guid DocumentId { get; set; }
    public Guid KnowledgeSourceId { get; set; }
}

public sealed class DocumentFragment
{
    public static Guid CreateId(Guid documentId, string extractionKey, int ordinal) => new(
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            documentId + "\0" + extractionKey + "\0" + ordinal))[..16]);

    public Guid Id { get; set; }
    public Guid DocumentId { get; set; }
    public int Ordinal { get; set; }
    public string Text { get; set; } = "";
    public string ContentHash { get; set; } = "";
    public string ExtractionKey { get; set; } = "";
    public int? Page { get; set; }
    public string? Section { get; set; }
    public DocumentFragmentOrigin? Origin { get; set; }
}

public sealed class DocumentUserAccess
{
    public Guid DocumentId { get; set; }
    public Guid UserId { get; set; }
}

public sealed class DocumentGroupAccess
{
    public Guid DocumentId { get; set; }
    public Guid GroupId { get; set; }
}
