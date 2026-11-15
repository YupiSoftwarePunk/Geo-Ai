namespace doc_reader.Infrastructure.Configuration;

public sealed record DocumentParserOptions(string SocketPath, int MaxInputBytes, int MaxResultBytes, int TimeoutSeconds)
{
    public static DocumentParserOptions? Read(IConfiguration configuration)
    {
        const string socketKey = "DOCUMENT_PARSER_SOCKET";
        const string inputKey = "DOCUMENT_PARSER_MAX_INPUT_BYTES";
        const string resultKey = "DOCUMENT_PARSER_MAX_RESULT_BYTES";
        const string timeoutKey = "DOCUMENT_PARSER_TIMEOUT_SECONDS";
        var socket = configuration[socketKey];
        if (string.IsNullOrWhiteSpace(socket) && new[] { inputKey, resultKey, timeoutKey }
                .All(key => string.IsNullOrWhiteSpace(configuration[key]))) return null;
        if (string.IsNullOrWhiteSpace(socket) || !Path.IsPathFullyQualified(socket))
            throw ConfigurationValue.Error(socketKey, "must be an absolute Unix socket path");

        return new(socket, Required(inputKey, Array.MaxLength), Required(resultKey, Array.MaxLength),
            Required(timeoutKey, int.MaxValue / 1000));

        int Required(string key, int max) => string.IsNullOrWhiteSpace(configuration[key])
            ? throw ConfigurationValue.Error(key, "is required when the document parser is configured")
            : ConfigurationValue.Integer(configuration, key, 0, 1, max);
    }
}
