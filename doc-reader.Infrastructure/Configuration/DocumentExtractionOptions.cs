using doc_reader.Infrastructure.Documents;

namespace doc_reader.Infrastructure.Configuration;

public sealed record DocumentExtractionOptions(TextFileEncoding TextEncoding = TextFileEncoding.Utf8,
    int? MaxCharacters = null, int? MaxSegments = null)
{
    public static DocumentExtractionOptions Read(IConfiguration configuration)
    {
        var encoding = configuration["DOCUMENT_TEXT_ENCODING"] switch
        {
            null or "" or "utf8" => TextFileEncoding.Utf8,
            "windows1251" => TextFileEncoding.Windows1251,
            _ => throw ConfigurationValue.Error("DOCUMENT_TEXT_ENCODING", "must be utf8 or windows1251")
        };
        int? Limit(string key) => string.IsNullOrWhiteSpace(configuration[key]) ? null : ConfigurationValue.Integer(configuration, key, 0, 1);
        return new(encoding, Limit("DOCUMENT_EXTRACTION_MAX_CHARACTERS"), Limit("DOCUMENT_EXTRACTION_MAX_SEGMENTS"));
    }
}
