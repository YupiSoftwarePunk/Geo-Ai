using doc_reader.Application.Exceptions;
using doc_reader.Infrastructure.Persistence;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Health;
using doc_reader.Infrastructure.Hosting;
using doc_reader.Api.Configuration;
using doc_reader.Api.OpenApi;

try
{
    LocalEnvironment.Load();
}
catch (ApplicationConfigurationException exception)
{
    Console.Error.WriteLine($"Configuration error: {exception.Message}");
    Environment.ExitCode = 1;
    return;
}
if (args.FirstOrDefault() == "documents")
{
    Environment.ExitCode = await doc_reader.Api.Commands.DocumentCommands.RunAsync(args[1..]);
    return;
}
var builder = WebApplication.CreateBuilder(args);
try
{
    SecretConfiguration.AddSecretFiles(builder.Configuration);
}
catch (ApplicationConfigurationException exception)
{
    Console.Error.WriteLine($"Configuration error: {exception.Message}");
    Environment.ExitCode = 1;
    return;
}

string connectionString;
HealthProbeOptions healthProbes;
BackendOptions backendOptions;
try
{
    connectionString = DatabaseConfiguration.GetConnectionString(builder.Configuration);
    backendOptions = BackendOptions.Read(builder.Configuration, builder.Environment.ContentRootPath);
    builder.Services.AddBackendForwardedHeaders(builder.Configuration);
    healthProbes = HealthProbeOptions.FromConfiguration(builder.Configuration, backendOptions.Endpoints);
    backendOptions.Storage.Prepare();
}
catch (ApplicationConfigurationException exception)
{
    Console.Error.WriteLine($"Configuration error: {exception.Message}");
    Environment.ExitCode = 1;
    return;
}

builder.AddBackend(connectionString, backendOptions, healthProbes);

var app = builder.Build();

try
{
    await app.Services.InitializeDatabaseAsync(app.Configuration["INITIAL_ADMIN_USERNAME"], app.Configuration["INITIAL_ADMIN_PASSWORD"]);
}
catch (Exception exception) when (exception is ApplicationConfigurationException or InvalidInitialAdministratorException)
{
    Console.Error.WriteLine($"Configuration error: {exception.Message}");
    Environment.ExitCode = 1;
    return;
}

app.UseBackend();

await using var localServices = await LocalDependencyManager.StartIfEnabledAsync(
    backendOptions, app.Logger,
    app.Lifetime.ApplicationStopping);

app.MapControllers();
app.MapBackendOpenApi();
app.Run();
