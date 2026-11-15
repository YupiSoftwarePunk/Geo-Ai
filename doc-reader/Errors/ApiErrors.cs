using System.Text.Json;
using doc_reader.Application.DTO.Errors;
using doc_reader.Application.Exceptions;
using doc_reader.Domain.Entities;
using Microsoft.AspNetCore.Mvc;

namespace doc_reader.Api.Errors;

public static class ApiErrors
{
    public sealed record Definition(int Status, string Code, string Title);

    public static readonly Definition InvalidRequest = new(400, "invalid_request", "Некорректный запрос.");
    public static readonly Definition DocumentTooLarge = new(413, "document_too_large", "Документ превышает настроенный размер.");
    public static readonly Definition DocumentExtractionFailed = new(400, "document_extraction_failed", "Не удалось извлечь текст документа. Проверьте формат, кодировку и ограничения.");
    public static readonly Definition PossibleOcrRequired = new(400, "possible_ocr_required", "В PDF есть изображения без извлечённого текста; возможно, требуется OCR.");
    public static readonly Definition InvalidSourceFile = new(400, "invalid_source_file", "Выберите файл из серверного каталога. Неверный идентификатор файла.");
    public static readonly Definition SourceFileChanged = new(409, "source_file_changed", "Файл изменился после выбора. Обновите каталог и выберите его снова.");
    public static readonly Definition DocumentVersionChanged = new(409, "document_version_changed", "Этот путь уже зарегистрирован с другим содержимым. Обновите существующий документ через refresh.");
    public static readonly Definition DocumentAlreadyRegistered = new(409, "document_already_registered", "Этот путь файла уже зарегистрирован. Используйте существующий документ.");
    public static readonly Definition DocumentReferenceConflict = new(409, "document_reference_conflict", "Пользователь, группа или источник недоступны. Проверьте назначения регистрации.");
    public static readonly Definition InvalidIdempotencyKey = new(400, "invalid_idempotency_key", "Idempotency-Key должен содержать один непустой UUID в формате D.");
    public static readonly Definition IdempotencyConflict = new(409, "idempotency_conflict", "Этот ключ уже использован с другим телом запроса.");
    public static readonly Definition MessageRequestInProgress = new(409, "message_request_in_progress", "Запрос уже принят. Проверьте историю; повторный запуск модели с этим ключом запрещён.");
    public static readonly Definition MessageResultUnavailable = new(409, "message_result_unavailable", "Сохранённый результат недоступен. Этот ключ нельзя использовать для повторной генерации.");
    public static readonly Definition MessageRequestInterrupted = new(409, "message_request_interrupted", "Предыдущий запрос прерван. Этот ключ нельзя использовать для повторной генерации.");
    public static readonly Definition ContextLimitExceeded = new(400, "context_limit_exceeded", "Запрос и инструкции не помещаются в настроенный контекст модели с резервом ответа. Сократите запрос или измените настройки контекста.");
    public static readonly Definition UserOwnsDocuments = new(409, "user_owns_documents", "Перед удалением пользователя необходимо передать владение документами.");
    public static readonly Definition UserHasConfigurationHistory = new(409, "user_has_configuration_history", "Пользователь указан автором сохранённой конфигурации. Удаление требует согласованной политики хранения истории.");
    public static readonly Definition ValidationFailed = new(400, "validation_failed", "Проверьте поля запроса.");
    public static readonly Definition SamplingValidationFailed = new(400, "sampling_validation_failed", "Проверьте столбцы, числа, единицы и критерии; неоднозначные или отсутствующие единицы необходимо уточнить.");
    public static readonly Definition InvalidCsrfToken = new(400, "invalid_csrf_token", "Недействительный токен защиты запроса. Обновите страницу.");
    public static readonly Definition NoReadableDocuments = new(400, "no_readable_documents", "No readable documents were found in the documents directory.");
    public static readonly Definition AuthenticationRequired = new(401, "authentication_required", "Требуется вход в систему.");
    public static readonly Definition InvalidCredentials = new(401, "invalid_credentials", "Неверный логин или пароль, либо вход временно заблокирован.");
    public static readonly Definition AccessDenied = new(403, "access_denied", "Недостаточно прав для выполнения операции.");
    public static readonly Definition OwnAccountDeletion = new(403, "own_account_deletion_forbidden", "Нельзя удалить собственный аккаунт.");
    public static readonly Definition NotFound = new(404, "not_found", "Ресурс не найден.");
    public static readonly Definition ChatNotFound = new(404, "chat_not_found", "Диалог не найден.");
    public static readonly Definition UserNotFound = new(404, "user_not_found", "Пользователь не найден.");
    public static readonly Definition MethodNotAllowed = new(405, "method_not_allowed", "Метод HTTP не поддерживается для этого ресурса.");
    public static readonly Definition UsernameAlreadyExists = new(409, "username_already_exists", "Такой логин уже существует.");
    public static readonly Definition LastAdministrator = new(409, "last_administrator", "Нельзя удалить последнего администратора. Сначала создайте другого администратора.");
    public static readonly Definition Conflict = new(409, "conflict", "Операция конфликтует с текущим состоянием ресурса.");
    public static readonly Definition RequestTooLarge = new(413, "request_too_large", "Превышен допустимый размер запроса.");
    public static readonly Definition UnsupportedMediaType = new(415, "unsupported_media_type", "Формат тела запроса не поддерживается.");
    public static readonly Definition RateLimitExceeded = new(429, "rate_limit_exceeded", "Слишком много запросов. Повторите позже.");
    public static readonly Definition InternalError = new(500, "internal_error", "Не удалось выполнить запрос.");
    public static readonly Definition NotImplemented = new(501, "not_implemented", "Маршрут зарегистрирован; бизнес-логика ещё не реализована. Для тестовых ответов включите API_FIXTURES_ENABLED.");
    public static readonly Definition ServiceUnavailable = new(503, "service_unavailable", "Сервис временно недоступен.");
    public static readonly Definition FeatureNotConfigured = new(503, "feature_not_configured", "Операция недоступна: не настроены обязательные ограничения. Обратитесь к администратору.");
    public static readonly Definition ChatGenerationFailed = new(503, "chat_generation_failed", "The chat message could not be completed.");
    public static readonly Definition QueryFailed = new(503, "query_failed", "The document query could not be completed.");
    public static readonly Definition DependenciesUnavailable = new(503, "dependencies_unavailable", "Зависимости сервиса не готовы.");
    public static readonly Definition InferenceOverloaded = new(503, "inference_overloaded", "Модель перегружена. Повторите запрос позже.");
    public static readonly Definition InferenceQueueTimeout = new(503, "inference_queue_timeout", "Превышено время ожидания модели в очереди.");
    public static readonly Definition InferenceDeadlineExceeded = new(503, "inference_deadline_exceeded", "Превышено общее время выполнения запроса к модели.");
    public static readonly Definition InferenceTimeout = new(503, "inference_timeout", "Модель не ответила за отведённое время.");
    public static readonly Definition InferenceUnavailable = new(503, "inference_unavailable", "Не удалось связаться с локальной моделью.");

    public static IReadOnlyList<Definition> InferenceFailures { get; } =
        [InferenceOverloaded, InferenceQueueTimeout, InferenceDeadlineExceeded, InferenceTimeout, InferenceUnavailable];

    public static Definition ForInferenceFailure(Exception exception, Definition fallback) => exception switch
    {
        MessageRequestException replay => replay.Failure switch
        {
            MessageRequestFailure.Conflict => IdempotencyConflict,
            MessageRequestFailure.InProgress => MessageRequestInProgress,
            MessageRequestFailure.ResultUnavailable => MessageResultUnavailable,
            MessageRequestFailure.ChatNotFound => ChatNotFound,
            MessageRequestFailure.NotFound => NotFound,
            MessageRequestFailure.Interrupted => MessageRequestInterrupted,
            MessageRequestFailure.AccessDenied => AccessDenied,
            MessageRequestFailure.NoReadableDocuments => NoReadableDocuments,
            MessageRequestFailure.ContextLimitExceeded => ContextLimitExceeded,
            MessageRequestFailure.Overloaded => InferenceOverloaded,
            MessageRequestFailure.QueueTimeout => InferenceQueueTimeout,
            MessageRequestFailure.DeadlineExceeded => InferenceDeadlineExceeded,
            MessageRequestFailure.RuntimeTimeout => InferenceTimeout,
            MessageRequestFailure.Unavailable => InferenceUnavailable,
            _ => fallback
        },
        ContextLimitExceededException => ContextLimitExceeded,
        InferenceOverloadedException => InferenceOverloaded,
        InferenceTimeoutException { Stage: InferenceTimeoutStage.Queue } => InferenceQueueTimeout,
        InferenceTimeoutException { Stage: InferenceTimeoutStage.Request } => InferenceDeadlineExceeded,
        InferenceTimeoutException => InferenceTimeout,
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests } => InferenceOverloaded,
        HttpRequestException => InferenceUnavailable,
        _ => fallback
    };

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static Definition ForStatus(int status) => status switch
    {
        400 => InvalidRequest,
        401 => AuthenticationRequired,
        403 => AccessDenied,
        404 => NotFound,
        405 => MethodNotAllowed,
        409 => Conflict,
        413 => RequestTooLarge,
        415 => UnsupportedMediaType,
        429 => RateLimitExceeded,
        500 => InternalError,
        501 => NotImplemented,
        503 => ServiceUnavailable,
        _ => new(status, "http_error", "Не удалось выполнить HTTP-запрос.")
    };

    public static ApiErrorResponse Create(HttpContext context, Definition error,
        IReadOnlyDictionary<string, string[]>? errors = null, IReadOnlyList<string>? supportedExtensions = null,
        string? healthStatus = null, IReadOnlyDictionary<string, DependencyHealthResponse>? results = null) =>
        new($"urn:doc-reader:error:{error.Code}", error.Title, error.Status, error.Code, context.TraceIdentifier,
            errors, supportedExtensions, healthStatus, results);

    public static ObjectResult ToResult(HttpContext context, Definition error,
        IReadOnlyDictionary<string, string[]>? errors = null, IReadOnlyList<string>? supportedExtensions = null) =>
        new(Create(context, error, errors, supportedExtensions))
        {
            StatusCode = error.Status,
            ContentTypes = { "application/problem+json" }
        };

    public static async Task WriteAsync(HttpContext context, Definition error,
        string? healthStatus = null, IReadOnlyDictionary<string, DependencyHealthResponse>? results = null)
    {
        context.Response.StatusCode = error.Status;
        context.Response.ContentType = "application/problem+json";
        if (!HttpMethods.IsHead(context.Request.Method))
            await context.Response.WriteAsJsonAsync(Create(context, error, healthStatus: healthStatus, results: results),
                Json, "application/problem+json", context.RequestAborted);
    }
}
