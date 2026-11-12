using doc_reader.Domain.Entities;

namespace doc_reader.Application.Models;

// A candidate retains its authenticated source coordinates regardless of search mode.
public sealed record SearchCandidate(string Source, string Text, DocumentFragmentReference? Reference = null, Guid? EvidenceId = null);
