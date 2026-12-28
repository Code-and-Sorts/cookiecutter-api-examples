namespace KittenClaws.Api;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;
using OpenTelemetry.Resources;

public enum LogExporter
{
    Otlp,
}

public static class Telemetry
{
    public static readonly IReadOnlyDictionary<string, object> Resource = new Dictionary<string, object>
    {
        ["cloud.platform"] = "gcp_cloud_functions",
        ["cloud.provider"] = "gcp",
        ["service.name"] = "kittenclaws",
    };

    public static IReadOnlyList<LogExporter> LogExporters(IConfiguration configuration)
    {
        var exporters = new List<LogExporter>();
        if (!string.IsNullOrEmpty(configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]) || !string.IsNullOrEmpty(configuration["OTEL_EXPORTER_OTLP_LOGS_ENDPOINT"]))
        {
            exporters.Add(LogExporter.Otlp);
        }
        return exporters;
    }

    // Without an exporter the platform's own console logging is all there is to do.
    public static IServiceCollection AddTelemetry(this IServiceCollection services, IConfiguration configuration)
    {
        var exporters = LogExporters(configuration);
        if (exporters.Count == 0)
        {
            return services;
        }

        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.Clear().AddAttributes(Resource).AddTelemetrySdk().AddEnvironmentVariableDetector())
            .WithLogging(logging =>
            {
                if (exporters.Contains(LogExporter.Otlp))
                {
                    logging.AddOtlpExporter((exporter, processor) =>
                    {
                        ConfigureOtlp(exporter, configuration);
                        exporter.TimeoutMilliseconds = Math.Min(exporter.TimeoutMilliseconds, 500);
                        // A synchronous exporter serializes concurrent requests behind a slow collector.
                        processor.ExportProcessorType = ExportProcessorType.Batch;
                    });
                }
            });
        // ASP.NET Core logs every request at Information, and the platform records requests already.
        services.AddLogging(logging => logging.AddFilter<OpenTelemetryLoggerProvider>("Microsoft.AspNetCore", LogLevel.Warning));
        services.AddSingleton<LogFlusher>();
        return services;
    }

    // AddOtlpExporter reads the general OTLP settings but ignores the logs-specific overrides.
    private static void ConfigureOtlp(OtlpExporterOptions exporter, IConfiguration configuration)
    {
        if (configuration["OTEL_EXPORTER_OTLP_LOGS_ENDPOINT"] is { Length: > 0 } endpoint)
        {
            exporter.Endpoint = new Uri(endpoint);
        }
        var protocol = configuration["OTEL_EXPORTER_OTLP_LOGS_PROTOCOL"];
        if (string.IsNullOrEmpty(protocol))
        {
            protocol = configuration["OTEL_EXPORTER_OTLP_PROTOCOL"];
        }
        exporter.Protocol = string.Equals(protocol, "grpc", StringComparison.OrdinalIgnoreCase)
            ? OtlpExportProtocol.Grpc : OtlpExportProtocol.HttpProtobuf;
        if (configuration["OTEL_EXPORTER_OTLP_LOGS_HEADERS"] is { Length: > 0 } headers)
        {
            exporter.Headers = headers;
        }
        if (int.TryParse(configuration["OTEL_EXPORTER_OTLP_LOGS_TIMEOUT"], out var timeout) && timeout > 0)
        {
            exporter.TimeoutMilliseconds = timeout;
        }
        if (Enum.TryParse<OtlpExportCompression>(configuration["OTEL_EXPORTER_OTLP_LOGS_COMPRESSION"], true, out var compression))
        {
            exporter.Compression = compression;
        }
    }
}

// Only one worker waits on the SDK. Requests arriving during an export share the next flush.
public sealed class LogFlusher(LoggerProvider provider)
{
    private const int BudgetMs = 500;
    private readonly Lock _gate = new();
    private Task _last = Task.CompletedTask;
    private Task? _queued;

    public async Task FlushAsync()
    {
        Task flush;
        lock (_gate)
        {
            _queued ??= _last.ContinueWith(_ =>
            {
                lock (_gate)
                {
                    _queued = null;
                }
                provider.ForceFlush(BudgetMs);
            }, TaskScheduler.Default);
            _last = flush = _queued;
        }

        try
        {
            await flush.WaitAsync(TimeSpan.FromMilliseconds(BudgetMs));
        }
        catch (Exception)
        {
            // Export failures must never replace the HTTP response.
            Console.Error.WriteLine("OpenTelemetry log flush failed or timed out.");
        }
    }
}
