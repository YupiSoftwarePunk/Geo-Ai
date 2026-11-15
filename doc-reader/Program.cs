using doc_reader.Application.Exceptions;
using doc_reader.Infrastructure.Persistence;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Health;
using doc_reader.Infrastructure.Hosting;
using doc_reader.Api.Configuration;
using doc_reader.Api.OpenApi;

if (args is ["document-parser"])
{
    Environment.ExitCode = await doc_reader.Api.Commands.DocumentParserCommand.RunAsync();
    if (Environment.ExitCode != 0) Console.Error.WriteLine("document_parser_unavailable");
    return;
}

try
{
    LocalEnvironment.Load();
}
catch (ApplicationConfigurationException exception)
{
    Console.Error.WriteLine(SafeConfigurationDiagnostic.Format(exception));
    Environment.ExitCode = 1;
    return;
}
if (args.FirstOrDefault() == "documents")
{
    Environment.ExitCode = await doc_reader.Api.Commands.DocumentCommands.RunAsync(args[1..]);
    return;
}
var builder = WebApplication.CreateBuilder(args);

string connectionString;
HealthProbeOptions healthProbes;
BackendOptions backendOptions;
try
{
    SecretConfiguration.AddSecretFiles(builder.Configuration);
    connectionString = DatabaseConfiguration.GetConnectionString(builder.Configuration);
    backendOptions = BackendOptions.Read(builder.Configuration, builder.Environment.ContentRootPath);
    healthProbes = HealthProbeOptions.FromConfiguration(builder.Configuration, backendOptions.Endpoints);
    backendOptions.Storage.Prepare();
    builder.AddBackend(connectionString, backendOptions, healthProbes);
    builder.Services.AddHostedService<DocumentProcessingWorker>();
    builder.Services.AddHostedService<MessageRequestRecoveryWorker>();
    builder.Services.AddHostedService<AuditRetentionWorker>();
    builder.Services.AddHostedService<AuditFailureRetryWorker>();
}
catch (ApplicationConfigurationException exception)
{
    Console.Error.WriteLine(SafeConfigurationDiagnostic.Format(exception));
    Environment.ExitCode = 1;
    return;
}

var app = builder.Build();

try
{
    await app.Services.InitializeDatabaseAsync(app.Configuration["INITIAL_ADMIN_USERNAME"], app.Configuration["INITIAL_ADMIN_PASSWORD"]);
}
catch (Exception exception) when (exception is ApplicationConfigurationException or InvalidInitialAdministratorException)
{
    Console.Error.WriteLine(SafeConfigurationDiagnostic.Format(exception));
    Environment.ExitCode = 1;
    return;
}

// The management CLI and startup diagnostics above retain their documented output.
// Once the HTTP backend is running, arbitrary managed console writes are suppressed.
Console.SetOut(new doc_reader.Infrastructure.Logging.RedactingConsoleWriter(Console.Out));
Console.SetError(new doc_reader.Infrastructure.Logging.RedactingConsoleWriter(Console.Error));
app.UseBackend();

await using var localServices = await LocalDependencyManager.StartIfEnabledAsync(
    backendOptions, app.Logger,
    app.Lifetime.ApplicationStopping);

app.MapControllers();
app.MapBackendOpenApi();
app.Run();
