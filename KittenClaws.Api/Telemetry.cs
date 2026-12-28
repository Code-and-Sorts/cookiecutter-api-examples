namespace KittenClaws.Api;

using System;
using System.Collections.Generic;
using Azure.Monitor.OpenTelemetry.Exporter;
using Microsoft.Azure.Functions.Worker.OpenTelemetry;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;
using OpenTelemetry.Resources;

public enum LogExporter
{
    AzureMonitor,
    Otlp,
}

public static class Telemetry
{
    public static readonly IReadOnlyDictionary<string, object> Resource = new Dictionary<string, object>
    {
        ["cloud.platform"] = "azure_functions",
        ["cloud.provider"] = "azure",
        ["service.name"] = "kittenclaws",
    };

    public static IReadOnlyList<LogExporter> LogExporters(IConfiguration configuration)
    {
        var exporters = new List<LogExporter>();
        if (!string.IsNullOrEmpty(configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"]))
        {
            exporters.Add(LogExporter.AzureMonitor);
        }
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

        var telemetry = services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.Clear().AddAttributes(Resource).AddTelemetrySdk().AddEnvironmentVariableDetector())
            .WithLogging(logging =>
            {
                if (exporters.Contains(LogExporter.AzureMonitor))
                {
                    logging.AddAzureMonitorLogExporter(options => options.ConnectionString = configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"]);
                }
                if (exporters.Contains(LogExporter.Otlp))
                {
                    logging.AddOtlpExporter((exporter, processor) =>
                    {
                        ConfigureOtlp(exporter, configuration);
                    });
                }
            });
        // ASP.NET Core logs every request at Information, and the platform records requests already.
        services.AddLogging(logging => logging.AddFilter<OpenTelemetryLoggerProvider>("Microsoft.AspNetCore", LogLevel.Warning));
        // Runs each invocation in the trace the host started and stops the host exporting the worker's logs again.
        telemetry.UseFunctionsWorkerDefaults();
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
