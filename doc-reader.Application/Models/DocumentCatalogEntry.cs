using doc_reader.Domain.Entities;

namespace doc_reader.Application.Models;

public sealed record DocumentCatalogEntry(Document Document, ProcessingJob? LastJob);
