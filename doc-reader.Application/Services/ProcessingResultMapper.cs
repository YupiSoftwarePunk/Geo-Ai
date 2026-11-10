using doc_reader.Application.DTO.Processing;
using doc_reader.Domain.Entities;

namespace doc_reader.Application.Services;

internal static class ProcessingResultMapper
{
    internal static ProcessingStatus Status(ProcessingJobState state) => state switch
    {
        ProcessingJobState.Queued => ProcessingStatus.Queued,
        ProcessingJobState.Processing => ProcessingStatus.Processing,
        ProcessingJobState.Succeeded => ProcessingStatus.Succeeded,
        ProcessingJobState.SucceededWithWarnings => ProcessingStatus.SucceededWithWarnings,
        _ => ProcessingStatus.Failed
    };

    internal static ProcessingIssue Warning(string warning) => warning switch
    {
        nameof(ProcessingWarning.ExtractionWarning) => new("extraction_warning", "При извлечении текста возникло предупреждение."),
        nameof(ProcessingWarning.MissingLocationMetadata) => new("missing_location_metadata", "Нет сведений о странице или разделе."),
        nameof(ProcessingWarning.PossibleOcrRequired) => new("possible_ocr_required", "На некоторых страницах есть изображения без извлечённого текста; может потребоваться OCR."),
        _ => new("processing_warning", "Обработка завершилась с предупреждением.")
    };

    internal static ProcessingIssue Failure(ProcessingFailure failure) => failure switch
    {
        ProcessingFailure.ExtractionFailed => new("extraction_failed", "Не удалось извлечь текст."),
        ProcessingFailure.NoReadableText => new("no_readable_text", "В документе нет доступного текста."),
        ProcessingFailure.PossibleOcrRequired => new("possible_ocr_required", "В PDF есть изображения без извлечённого текста; возможно, требуется OCR."),
        ProcessingFailure.DocumentChanged => new("document_changed", "Документ изменился во время обработки."),
        ProcessingFailure.AccessRevoked => new("access_revoked", "Доступ для обработки отозван."),
        ProcessingFailure.EmbeddingUnavailable => new("embedding_unavailable", "Сервис векторизации недоступен или вернул некорректные векторы; проверьте размерность модели."),
        ProcessingFailure.IndexUnavailable => new("index_unavailable", "Индекс недоступен или его параметры несовместимы с моделью; проверьте Qdrant и размерность коллекции."),
        _ => new("processing_failed", "Не удалось обработать документ.")
    };
}
