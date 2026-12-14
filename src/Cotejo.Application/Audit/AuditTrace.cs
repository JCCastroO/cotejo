using System.Diagnostics;

namespace Cotejo.Application.Audit;

/// <summary>
/// The trace id Audit stores with an entry. The outbox relay runs every handler inside an activity parented by the
/// outbox row's <c>traceparent</c> (ADR-0008 section 3), so the current activity's trace id is the row's trace id;
/// it is not an event field (ADR-0013 section 7).
/// </summary>
internal static class AuditTrace
{
    /// <summary>The W3C trace id of the current activity, or <see langword="null"/> when there is none.</summary>
    public static string? CurrentTraceId() =>
        Activity.Current is { IdFormat: ActivityIdFormat.W3C } activity ? activity.TraceId.ToHexString() : null;
}
