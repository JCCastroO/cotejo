using System.Diagnostics;

namespace Cotejo.Application.Abstractions.Telemetry;

/// <summary>
/// Telemetry names owned by <c>Cotejo.Application</c> (ADR-0010 section 6). ServiceDefaults registers
/// the source by the <c>Cotejo.*</c> wildcard, so it never references this project.
/// </summary>
public static class ApplicationTelemetry
{
    /// <summary>Name of the <see cref="ActivitySource"/> used by the mediator behaviours.</summary>
    public const string ActivitySourceName = "Cotejo.Application";

    /// <summary>The shared activity source of the Application layer.</summary>
    public static readonly ActivitySource ActivitySource = new(ActivitySourceName);
}
