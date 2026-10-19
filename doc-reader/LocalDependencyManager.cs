using System.Diagnostics;
using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

internal sealed class LocalDependencyManager : IAsyncDisposable
{
    private const string OllamaUrl = "http://127.0.0.1:11434";
    private const string QdrantUrl = "http://127.0.0.1:6333/healthz";
    private const int StartupTimeoutSeconds = 120;

    private readonly ILogger _logger;
    private readonly ConcurrentQueue<string> _qdrantOutput = new();
    private Process? _ollamaProcess;
    private Process? _qdrantProcess;

    private LocalDependencyManager(ILogger logger)
    {
        _logger = logger;
    }

    public static async Task<LocalDependencyManager?> StartIfEnabledAsync(
        ILogger logger,
        CancellationToken cancellationToken)
    {
        if (!bool.TryParse(Environment.GetEnvironmentVariable("START_LOCAL_SERVICES"), out var enabled) || !enabled)
        {
            return null;
        }

        var manager = new LocalDependencyManager(logger);
        try
        {
            manager._logger.LogInformation("Starting the Ollama service...");
            manager._ollamaProcess = StartProcess("Ollama", "ollama", "serve", "/app", manager._logger);

            manager._logger.LogInformation("Starting the Qdrant service...");
            manager._qdrantProcess = StartProcess(
                "Qdrant",
                "/qdrant/qdrant",
                "--config-path config/production.yaml",
                "/qdrant",
                manager._logger,
                manager._qdrantOutput);

            await manager.WaitForServiceAsync("Ollama", $"{OllamaUrl}/api/tags", cancellationToken);
            await manager.WaitForServiceAsync("Qdrant", QdrantUrl, cancellationToken);

            await manager.PullModelAsync("qwen3.5:4b", cancellationToken);
            await manager.PullModelAsync("nomic-embed-text", cancellationToken);

            return manager;
        }
        catch
        {
            await manager.DisposeAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopProcessAsync(_ollamaProcess);
        await StopProcessAsync(_qdrantProcess);
    }

    private async Task WaitForServiceAsync(string serviceName, string healthUrl, CancellationToken cancellationToken)
    {
        using var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        string? lastFailure = null;
        for (var attempt = 0; attempt < StartupTimeoutSeconds; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var serviceProcess = serviceName == "Qdrant" ? _qdrantProcess : _ollamaProcess;
            if (serviceProcess?.HasExited == true)
            {
                // Drain asynchronous stdout/stderr callbacks before capturing the crash details.
                await serviceProcess.WaitForExitAsync(cancellationToken);
                throw new InvalidOperationException(
                    $"{serviceName} exited during startup with exit code {serviceProcess.ExitCode}. " +
                    $"Recent {serviceName} output:{Environment.NewLine}{GetRecentOutput(serviceName)}");
            }

            try
            {
                using var response = await httpClient.GetAsync(healthUrl, cancellationToken);
                if (response.IsSuccessStatusCode)
                {
                    _logger.LogInformation("{ServiceName} is ready.", serviceName);
                    return;
                }

                lastFailure = $"HTTP {(int)response.StatusCode} ({response.StatusCode})";
            }
            catch (HttpRequestException exception)
            {
                // The service may need a few seconds to bind its local port.
                lastFailure = exception.GetBaseException().Message;
            }
            catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
            {
                // Retry if this individual health request timed out.
                lastFailure = exception.GetBaseException().Message;
            }

            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
        }

        throw new TimeoutException(
            $"{serviceName} did not respond at {healthUrl} within {StartupTimeoutSeconds} seconds. " +
            $"Last check: {lastFailure ?? "no response"}.{Environment.NewLine}" +
            $"Recent {serviceName} output:{Environment.NewLine}{GetRecentOutput(serviceName)}");
    }

    private string GetRecentOutput(string serviceName)
    {
        var output = serviceName == "Qdrant" ? _qdrantOutput : null;
        if (output is null || output.IsEmpty)
        {
            return "<no captured output>";
        }

        return string.Join(Environment.NewLine, output);
    }

    private async Task PullModelAsync(string modelName, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Ensuring Ollama model {ModelName} is available.", modelName);
        using var process = StartProcess("Ollama model pull", "ollama", $"pull {modelName}", "/app", _logger);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch
        {
            await StopProcessAsync(process);
            throw;
        }

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"Ollama failed to download model '{modelName}'.");
        }
    }

    private static Process StartProcess(
        string processName,
        string executable,
        string arguments,
        string workingDirectory,
        ILogger logger,
        ConcurrentQueue<string>? capturedOutput = null)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, eventArgs) =>
        {
            if (!string.IsNullOrWhiteSpace(eventArgs.Data))
            {
                CaptureOutput(capturedOutput, $"stdout: {eventArgs.Data}");
                logger.LogInformation("{ProcessName}: {Output}", processName, eventArgs.Data);
            }
        };
        process.ErrorDataReceived += (_, eventArgs) =>
        {
            if (!string.IsNullOrWhiteSpace(eventArgs.Data))
            {
                CaptureOutput(capturedOutput, $"stderr: {eventArgs.Data}");
                logger.LogWarning("{ProcessName}: {Output}", processName, eventArgs.Data);
            }
        };

        if (!process.Start())
        {
            process.Dispose();
            throw new InvalidOperationException($"Could not start '{executable}'.");
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    private static void CaptureOutput(ConcurrentQueue<string>? output, string line)
    {
        if (output is null)
        {
            return;
        }

        output.Enqueue(line);
        while (output.Count > 40)
        {
            output.TryDequeue(out _);
        }
    }

    private static async Task StopProcessAsync(Process? process)
    {
        if (process is null)
        {
            return;
        }

        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
        }
        catch (InvalidOperationException)
        {
            // The process already exited while the app was shutting down.
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // The process exited between checking and sending the shutdown signal.
        }
        finally
        {
            process.Dispose();
        }
    }
}
