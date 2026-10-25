namespace doc_reader.Services;

public sealed record ChatHistoryOptions(int MaxMessages);

public sealed class InvalidInitialAdministratorException() : Exception(
    "For the first launch, configure INITIAL_ADMIN_USERNAME (3–100 ASCII letters, digits, dots, underscores or hyphens) and INITIAL_ADMIN_PASSWORD (12–128 characters). No default password is provided.");
