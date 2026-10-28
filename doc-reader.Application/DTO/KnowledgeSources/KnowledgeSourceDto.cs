using System.ComponentModel.DataAnnotations;
using doc_reader.Application.DTO.Agents;

namespace doc_reader.Application.DTO.KnowledgeSources;

public sealed record KnowledgeSourceResponse(Guid Id, string Name, string Description, bool IsEnabled, AccessPolicy Access);
public sealed record SaveKnowledgeSourceRequest([Required] string Name, string Description, bool IsEnabled, [Required] AccessPolicy Access);
