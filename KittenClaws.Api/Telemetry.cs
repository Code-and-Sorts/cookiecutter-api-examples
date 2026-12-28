namespace KittenClaws.Api;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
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
        ["cloud.platform"] = "aws_lambda",
        ["cloud.provider"] = "aws",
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
                        // Lambda can freeze the process as soon as the invocation returns.
                        processor.ExportProcessorType = ExportProcessorType.Simple;
                    });
                }
            });
        // ASP.NET Core logs every request at Information, and the platform records requests already.
        services.AddLogging(logging => logging.AddFilter<OpenTelemetryLoggerProvider>("Microsoft.AspNetCore", LogLevel.Warning));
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

    // Logs carry the caller's trace and span ids when the request has a traceparent header, in any casing.
    public static Activity? StartRequestActivity(IDictionary<string, string>? headers)
    {
        string? Header(string name) => headers?.FirstOrDefault(header => string.Equals(header.Key, name, StringComparison.OrdinalIgnoreCase)).Value;

        if (!ActivityContext.TryParse(Header("traceparent"), Header("tracestate"), out var parent))
        {
            return null;
        }
        return new Activity("kittenclaws").SetParentId(parent.TraceId, parent.SpanId, parent.TraceFlags).Start();
    }
}
