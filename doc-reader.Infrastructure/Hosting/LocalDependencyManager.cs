using System.Diagnostics;
using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using doc_reader.Infrastructure.Configuration;

namespace doc_reader.Infrastructure.Hosting;

public sealed class LocalDependencyManager : IAsyncDisposable
{
    private const int StartupTimeoutSeconds = 120;

    private readonly ILogger _logger;
    private readonly BackendOptions _options;
    private readonly ConcurrentQueue<string> _qdrantOutput = new();
    private readonly List<Process> _ollamaProcesses = [];
    private Process? _qdrantProcess;

    private LocalDependencyManager(BackendOptions options, ILogger logger)
    {
        _logger = logger;
        _options = options;
    }

    public static async Task<LocalDependencyManager?> StartIfEnabledAsync(
        BackendOptions options,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        if (!options.StartLocalServices)
        {
            return null;
        }
        if (options.Inference.Provider == InferenceProvider.OpenAi)
            throw new ApplicationConfigurationException("START_LOCAL_SERVICES must be false for an externally managed inference runtime.");

        var manager = new LocalDependencyManager(options, logger);
        try
        {
            for (var worker = 0; worker < options.Model.Workers; worker++)
            {
                manager._logger.LogInformation("Starting Ollama worker {Worker} of {Workers}...", worker + 1, options.Model.Workers);
                manager._ollamaProcesses.Add(StartProcess("Ollama worker " + (worker + 1), "ollama", ["serve"], "/app", manager._logger,
                    environment: CreateOllamaEnvironment(options, worker)));
            }

            manager._logger.LogInformation("Starting the Qdrant service...");
            manager._qdrantProcess = StartProcess(
                "Qdrant",
                "/qdrant/qdrant",
                ["--config-path", "config/production.yaml"],
                "/qdrant",
                manager._logger,
                manager._qdrantOutput,
                new Dictionary<string, string>
                {
                    ["QDRANT__SERVICE__HOST"] = options.Endpoints.QdrantHost.Equals("localhost", StringComparison.OrdinalIgnoreCase) ? "127.0.0.1" : options.Endpoints.QdrantHost,
                    ["QDRANT__SERVICE__HTTP_PORT"] = options.Endpoints.QdrantHttpPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["QDRANT__SERVICE__GRPC_PORT"] = options.Endpoints.QdrantGrpcPort.ToString(System.Globalization.CultureInfo.InvariantCulture)
                });

            for (var worker = 0; worker < options.Model.Workers; worker++)
                await manager.WaitForServiceAsync("Ollama worker " + (worker + 1),
                    new Uri(options.OllamaWorkerEndpoints[worker], "api/tags").AbsoluteUri,
                    cancellationToken, manager._ollamaProcesses[worker]);
            await manager.WaitForServiceAsync("Qdrant", options.Endpoints.QdrantHealth.AbsoluteUri, cancellationToken);

            foreach (var model in new[] { options.Model.ChatModel, options.Model.EmbeddingModel }.Distinct())
                await manager.PullModelAsync(model, cancellationToken);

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
        foreach (var process in _ollamaProcesses) await StopProcessAsync(process);
        _ollamaProcesses.Clear();
        await StopProcessAsync(_qdrantProcess);
    }

    private async Task WaitForServiceAsync(string serviceName, string healthUrl, CancellationToken cancellationToken, Process? serviceProcess = null)
    {
        using var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        string? lastFailure = null;
        for (var attempt = 0; attempt < StartupTimeoutSeconds; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            serviceProcess ??= _qdrantProcess;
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
        using var process = StartProcess("Ollama model pull", "ollama", ["pull", modelName], "/app", _logger,
            environment: CreateOllamaEnvironment(_options));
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

    internal static Dictionary<string, string> CreateOllamaEnvironment(BackendOptions options, int worker = 0) => new()
    {
        ["OLLAMA_HOST"] = options.OllamaWorkerEndpoints[worker].GetLeftPart(UriPartial.Authority),
        ["OLLAMA_NUM_PARALLEL"] = (options.Model.Workers > 1 && options.Model.ChatModel.StartsWith("qwen3.5:", StringComparison.OrdinalIgnoreCase)
            ? 1 : options.Model.NumParallel).ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["OLLAMA_MAX_QUEUE"] = options.Model.MaxQueue.ToString(System.Globalization.CultureInfo.InvariantCulture)
    };

    private static Process StartProcess(
        string processName,
        string executable,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        ILogger logger,
        ConcurrentQueue<string>? capturedOutput = null,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
        if (environment is not null)
            foreach (var setting in environment) startInfo.Environment[setting.Key] = setting.Value;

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
