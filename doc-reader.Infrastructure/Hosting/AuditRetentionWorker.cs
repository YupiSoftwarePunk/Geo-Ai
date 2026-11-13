using Npgsql;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace doc_reader.Infrastructure.Hosting;

public sealed record AuditRetentionOptions(int? RetainDays, int? IntervalSeconds, int? BatchSize, string? ConnectionString)
{
    public override string ToString() => "AuditRetentionOptions { ConnectionString = [redacted] }";
    public bool Enabled => RetainDays.HasValue && IntervalSeconds.HasValue && BatchSize.HasValue && !string.IsNullOrWhiteSpace(ConnectionString);
    public void Validate()
    {
        if ((RetainDays.HasValue || IntervalSeconds.HasValue || BatchSize.HasValue || !string.IsNullOrWhiteSpace(ConnectionString)) &&
            (!Enabled || RetainDays <= 0 || IntervalSeconds <= 0 || BatchSize <= 0 ||
             (long)IntervalSeconds.GetValueOrDefault() * 1000 > uint.MaxValue - 1L))
            throw new ArgumentException("Audit retention settings must all be positive or omitted.");
    }
}

public sealed class AuditRetentionWorker(AuditRetentionOptions options, ILogger<AuditRetentionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        options.Validate();
        if (!options.Enabled) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.IntervalSeconds!.Value));
        do
        {
            try
            {
                await using var connection = new NpgsqlConnection(options.ConnectionString);
                await connection.OpenAsync(stoppingToken);
                await using var command = new NpgsqlCommand("SELECT public.audit_retention_purge(@days, @batch, @request)", connection);
                command.Parameters.AddWithValue("days", options.RetainDays!.Value);
                command.Parameters.AddWithValue("batch", options.BatchSize!.Value);
                command.Parameters.AddWithValue("request", Guid.NewGuid().ToString("N"));
                await command.ExecuteScalarAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception error) { logger.LogError("Audit retention failed: {ExceptionType}", error.GetType().Name); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
