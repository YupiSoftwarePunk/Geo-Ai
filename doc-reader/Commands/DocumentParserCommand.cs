using System.Globalization;
using doc_reader.Application.Models;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Documents;

namespace doc_reader.Api.Commands;

internal static class DocumentParserCommand
{
    internal static async Task<int> RunAsync()
    {
        if (!OperatingSystem.IsLinux()) return 1;

        try
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            var options = DocumentParserOptions.Read(builder.Configuration);
            if (options is null ||
                !TryBytes(builder.Configuration["DOCUMENT_PARSER_MEMORY_BYTES"], out var memory) || memory == 0 ||
                !TryBytes(builder.Configuration["DOCUMENT_PARSER_TOTAL_MEMORY_BYTES"], out var totalMemory) || totalMemory < memory ||
                !HasLimits(memory, totalMemory - memory))
                return 1;

            // Docker's private cgroup namespace exposes the container's limits at the mount root.
            File.Delete(options.SocketPath);
            builder.WebHost.ConfigureKestrel(server =>
            {
                server.ListenUnixSocket(options.SocketPath);
                server.Limits.MaxRequestBodySize = options.MaxInputBytes;
            });
            await using var app = builder.Build();
            using var admission = new SemaphoreSlim(1);
            app.MapPost(DocumentParserProtocol.Route, async (HttpContext context) =>
            {
                if (!admission.Wait(0))
                {
                    context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                    return;
                }
                try
                {
                    if (!HasLimits(memory, totalMemory - memory))
                    {
                        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                        return;
                    }
                    await ParseAsync(context, options);
                }
                finally { admission.Release(); }
            });
            await app.RunAsync();
            return 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            ApplicationConfigurationException or InvalidOperationException or ArgumentException)
        {
            return 1;
        }
    }

    private static async Task ParseAsync(HttpContext context, DocumentParserOptions options)
    {
        var token = context.RequestAborted;
        var extension = context.Request.Headers[DocumentParserProtocol.FormatHeader].ToString();
        if (!DocumentParserProtocol.RequiresIsolation(extension) || context.Request.ContentLength is not long length)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        if (length > options.MaxInputBytes)
        {
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return;
        }

        using var completed = new ManualResetEventSlim();
        var watchdog = new Thread(() =>
        {
            if (!completed.Wait(TimeSpan.FromSeconds(options.TimeoutSeconds))) Environment.Exit(124);
        }) { IsBackground = true };
        watchdog.Start();
        try
        {
            var settings = DocumentParserProtocol.DecodeOptions(context.Request.Headers[DocumentParserProtocol.OptionsHeader].ToString());
            using var extractor = new DocumentTextExtractor(settings);
            var input = new byte[(int)length];
            await context.Request.Body.ReadExactlyAsync(input, token);
            // The caller supplies the actual source identity when it validates the returned result.
            var result = await extractor.ExtractAsync(new("isolated", "payload" + extension, "application/octet-stream", new string('0', 64)), input, token);
            var output = await DocumentParserProtocol.EncodeResultAsync(result, options.MaxResultBytes, token);
            if (output is null)
            {
                context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                return;
            }
            context.Response.ContentType = "application/json";
            context.Response.ContentLength = output.Length;
            await context.Response.Body.WriteAsync(output, token);
        }
        catch (Exception error) when (!context.Response.HasStarted &&
            error is IOException or ArgumentException or FormatException or System.Text.Json.JsonException)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
        }
        finally
        {
            completed.Set();
            watchdog.Join();
        }
    }

    private static bool HasLimits(long memory, long swap)
    {
        try
        {
            return HasLimits(File.ReadAllLines("/proc/self/cgroup"), File.ReadAllText("/sys/fs/cgroup/memory.max"),
                File.ReadAllText("/sys/fs/cgroup/memory.swap.max"), memory, swap);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static bool HasLimits(IEnumerable<string> membership, string memoryLimit, string swapLimit, long memory, long swap) =>
        membership.Contains("0::/", StringComparer.Ordinal) &&
        TryBytes(memoryLimit.Trim(), out var actualMemory) && actualMemory == memory &&
        TryBytes(swapLimit.Trim(), out var actualSwap) && actualSwap == swap;

    private static bool TryBytes(string? value, out long bytes) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out bytes);

}
