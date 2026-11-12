namespace doc_reader.Application.Models;

// Provider-independent generation parameters; credentials and runtime addresses stay in Infrastructure.
public sealed record TextGenerationOptions(string Model, int ContextTokens, double? Temperature = null, int? MaxOutputTokens = null, bool JsonOutput = false, string? JsonSchema = null);
