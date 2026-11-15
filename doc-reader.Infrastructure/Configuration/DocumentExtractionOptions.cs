using doc_reader.Infrastructure.Documents;

namespace doc_reader.Infrastructure.Configuration;

public sealed record DocumentExtractionOptions(TextFileEncoding TextEncoding = TextFileEncoding.Utf8,
    int? MaxCharacters = null, int? MaxSegments = null)
{
    public CsvExtractionOptions? Csv { get; init; }
    public XlsxExtractionOptions? Xlsx { get; init; }
    public int? MaxArchiveEntries { get; init; }
    public long? MaxArchiveUncompressedBytes { get; init; }
    public int? MaxArchiveXmlDepth { get; init; }
    public int? MaxArchivePartBytes { get; init; }
    public int? MaxArchiveXmlCharacters { get; init; }
    public int? MaxArchiveXmlElements { get; init; }
    public int? MaxPdfStackDepth { get; init; }
    public int? MaxPdfPages { get; init; }
    public int? MaxRtfDepth { get; init; }
    public int? MaxFragments { get; init; }
    public int? MaxSpreadsheetSnapshotBytes { get; init; }
    public bool RequireIsolatedPdfAndOffice { get; init; }
    public DocumentParserOptions? Parser { get; init; }

    public static DocumentExtractionOptions Read(IConfiguration configuration)
    {
        var encoding = configuration["DOCUMENT_TEXT_ENCODING"] switch
        {
            null or "" or "utf8" => TextFileEncoding.Utf8,
            "windows1251" => TextFileEncoding.Windows1251,
            _ => throw ConfigurationValue.Error("DOCUMENT_TEXT_ENCODING", "must be utf8 or windows1251")
        };
        int? Limit(string key) => string.IsNullOrWhiteSpace(configuration[key]) ? null : ConfigurationValue.Integer(configuration, key, 0, 1);
        var archiveEntries = Limit("DOCUMENT_ARCHIVE_MAX_ENTRIES");
        var archiveBytesText = configuration["DOCUMENT_ARCHIVE_MAX_UNCOMPRESSED_BYTES"];
        long? archiveBytes = null;
        if (!string.IsNullOrWhiteSpace(archiveBytesText))
        {
            if (!long.TryParse(archiveBytesText, System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var parsedBytes) || parsedBytes <= 0)
                throw ConfigurationValue.Error("DOCUMENT_ARCHIVE_MAX_UNCOMPRESSED_BYTES", "must be a positive integer");
            archiveBytes = parsedBytes;
        }
        var archiveDepth = Limit("DOCUMENT_ARCHIVE_MAX_XML_DEPTH");
        if (archiveEntries.HasValue != archiveBytes.HasValue || archiveEntries.HasValue != archiveDepth.HasValue)
            throw ConfigurationValue.Error("DOCUMENT_ARCHIVE_MAX_ENTRIES", "archive limits must be configured together");
        var result = new DocumentExtractionOptions(encoding, Limit("DOCUMENT_EXTRACTION_MAX_CHARACTERS"), Limit("DOCUMENT_EXTRACTION_MAX_SEGMENTS"))
        {
            MaxArchiveEntries = archiveEntries, MaxArchiveUncompressedBytes = archiveBytes, MaxArchiveXmlDepth = archiveDepth,
            MaxArchivePartBytes = Limit("DOCUMENT_ARCHIVE_MAX_PART_BYTES"),
            MaxArchiveXmlCharacters = Limit("DOCUMENT_ARCHIVE_MAX_XML_CHARACTERS"),
            MaxArchiveXmlElements = Limit("DOCUMENT_ARCHIVE_MAX_XML_ELEMENTS"),
            MaxPdfStackDepth = Limit("DOCUMENT_PDF_MAX_STACK_DEPTH"), MaxPdfPages = Limit("DOCUMENT_PDF_MAX_PAGES"),
            MaxRtfDepth = Limit("DOCUMENT_RTF_MAX_DEPTH"), MaxFragments = Limit("DOCUMENT_EXTRACTION_MAX_FRAGMENTS"),
            MaxSpreadsheetSnapshotBytes = Limit("DOCUMENT_SPREADSHEET_MAX_SNAPSHOT_BYTES"),
            RequireIsolatedPdfAndOffice = ConfigurationValue.Boolean(configuration, "DOCUMENT_REQUIRE_ISOLATED_PDF_OFFICE", false),
            Parser = DocumentParserOptions.Read(configuration)
        };
        if (!ConfigurationValue.Boolean(configuration, "DOCUMENT_SPREADSHEET_ENABLED", false)) return result;
        int Required(string key) => string.IsNullOrWhiteSpace(configuration[key])
            ? throw ConfigurationValue.Error(key, "is required when structured spreadsheet extraction is enabled")
            : ConfigurationValue.Integer(configuration, key, 0, 1);
        var bytes = Required("DOCUMENT_SPREADSHEET_MAX_BYTES");
        var rows = Required("DOCUMENT_SPREADSHEET_MAX_ROWS");
        var columns = Required("DOCUMENT_SPREADSHEET_MAX_COLUMNS");
        var cells = Required("DOCUMENT_SPREADSHEET_MAX_CELLS");
        var expanded = Required("DOCUMENT_SPREADSHEET_MAX_UNCOMPRESSED_BYTES");
        var entries = Required("DOCUMENT_SPREADSHEET_MAX_ARCHIVE_ENTRIES");
        var sheets = Required("DOCUMENT_SPREADSHEET_MAX_SHEETS");
        var delimiter = configuration["DOCUMENT_CSV_DELIMITER"] switch
        {
            null or "" or "auto" => (char?)null,
            "comma" => ',',
            "semicolon" => ';',
            "tab" => '\t',
            _ => throw ConfigurationValue.Error("DOCUMENT_CSV_DELIMITER", "must be auto, comma, semicolon or tab")
        };
        return result with
        {
            Csv = new CsvExtractionOptions
            {
                MaxBytes = bytes,
                MaxRows = rows,
                MaxColumns = columns,
                MaxCells = cells,
                Delimiter = delimiter,
                HeaderRow = Limit("DOCUMENT_CSV_HEADER_ROW"),
                Encoding = encoding
            },
            Xlsx = new XlsxExtractionOptions
            {
                MaxBytes = bytes,
                MaxRows = rows,
                MaxColumns = columns,
                MaxCells = cells,
                MaxUncompressedBytes = expanded,
                MaxArchiveEntries = entries,
                MaxSheets = sheets,
                HeaderRow = Limit("DOCUMENT_XLSX_HEADER_ROW"),
                UnitRow = Limit("DOCUMENT_XLSX_UNIT_ROW")
            }
        };
    }
}
