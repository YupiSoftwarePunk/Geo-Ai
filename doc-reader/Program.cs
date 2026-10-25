using doc_reader.Data;
using doc_reader.Endpoints;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Health;
using doc_reader.Infrastructure.Hosting;
using doc_reader.Services;
using Microsoft.EntityFrameworkCore;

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
var builder = WebApplication.CreateBuilder(args);

string connectionString;
HealthProbeOptions healthProbes;
BackendOptions backendOptions;
try
{
    connectionString = DatabaseConfiguration.GetConnectionString(builder.Configuration);
    backendOptions = BackendOptions.Read(builder.Configuration, builder.Environment.ContentRootPath);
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
    await using var scope = app.Services.CreateAsyncScope();
    var database = scope.ServiceProvider.GetRequiredService<ChatDbContext>();
    await database.Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<AccountService>().BootstrapAsync(app.Configuration["INITIAL_ADMIN_USERNAME"], app.Configuration["INITIAL_ADMIN_PASSWORD"]);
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

app.MapQueryEndpoints();
app.MapControllers();
app.Run();
