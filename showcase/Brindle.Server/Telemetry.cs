using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Brindle.Server;

/// <summary>
/// What a host says about itself to whoever is collecting: traces, metrics and its log, over OTLP.
/// </summary>
public static class Telemetry
{
    /// <summary>The standard setting naming where to send it. Aspire sets it on everything it starts.</summary>
    public const string Endpoint = "OTEL_EXPORTER_OTLP_ENDPOINT";

    // begin-snippet: brindleTelemetry
    public static IHostApplicationBuilder AddBrindleTelemetry(this IHostApplicationBuilder builder, string service)
    {
        // Scry's spans and instruments cost nothing until something listens, and nothing listens
        // unless there is somewhere to send what it hears: a host run on its own collects nothing.
        if (builder.Configuration[Endpoint] is not {Length: > 0})
        {
            return builder;
        }

        builder.Logging.AddOpenTelemetry(
            _ =>
            {
                _.IncludeFormattedMessage = true;
                _.IncludeScopes = true;
            });

        builder.Services
            .AddOpenTelemetry()
            .ConfigureResource(_ => _.AddService(service, serviceInstanceId: Node.Name(builder.Configuration)))
            .WithTracing(
                _ => _
                    // A query's span, with its source, its outcome and its rows, and a command's.
                    .AddSource(ScryInstrumentation.ActivitySourceName)

                    // The request each of those was part of, and what the worker was handed.
                    .AddSource("Microsoft.AspNetCore")
                    .AddSource("Wolverine"))
            .WithMetrics(
                _ => _
                    .AddMeter(ScryInstrumentation.MeterName)
                    .AddMeter(ClientReleases.MeterName)
                    .AddMeter("Microsoft.AspNetCore.Hosting")
                    .AddMeter("Microsoft.AspNetCore.Server.Kestrel")
                    .AddMeter("Wolverine:" + service))
            .UseOtlpExporter();
        return builder;
    }
    // end-snippet
}
