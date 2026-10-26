using System.Text.Json.Serialization;

namespace doc_reader.Contracts.Draft;

public sealed class ContractEnumConverter<T>() : JsonStringEnumConverter<T>(namingPolicy: null, allowIntegerValues: false)
    where T : struct, Enum;
