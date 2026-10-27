using System.Text.Json.Serialization;

namespace doc_reader.Application.DTO.Serialization;

public sealed class StringEnumConverter<T>() : JsonStringEnumConverter<T>(namingPolicy: null, allowIntegerValues: false)
    where T : struct, Enum;
