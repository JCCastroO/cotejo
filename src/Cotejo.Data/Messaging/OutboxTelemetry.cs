using System.Diagnostics;

namespace Cotejo.Data.Messaging;

/// <summary>
/// Tracing of the outbox relay (task #34). Every dispatch of an outbox message starts an activity of
/// <see cref="ActivitySourceName"/>, parented by the message's stored <c>traceparent</c>, so one trace spans
/// producer, outbox and consumer. ServiceDefaults exports it through its <c>Cotejo.*</c> wildcard source.
/// </summary>
public static class OutboxTelemetry
{
    /// <summary>The name of the outbox <see cref="System.Diagnostics.ActivitySource"/>.</summary>
    public const string ActivitySourceName = "Cotejo.Outbox";

    internal static readonly ActivitySource ActivitySource = new(ActivitySourceName);

    /// <summary>
    /// Starts the activity of one dispatch: a child of <paramref name="traceParent"/> when it is a valid W3C
    /// <c>traceparent</c>, otherwise a root activity, never a child of whatever activity is current in the relay.
    /// <see cref="Activity.Current"/> is set to the new activity (or <see langword="null"/> when nobody
    /// listens); the caller's async method restores its own value when it returns.
    /// </summary>
    internal static Activity? StartDispatch(Guid messageId, string eventType, string? traceParent, int attempt)
    {
        // A null parent context would make StartActivity fall back to Activity.Current.
        Activity.Current = null;
        var parent = ActivityContext.TryParse(traceParent, traceState: null, isRemote: true, out var context)
            ? context
            : default;

        var activity = ActivitySource.StartActivity($"process {eventType}", ActivityKind.Consumer, parent);
        if (activity is { IsAllDataRequested: true })
        {
            activity.SetTag("messaging.system", "cotejo.outbox");
            activity.SetTag("messaging.operation.type", "process");
            activity.SetTag("messaging.destination.name", eventType);
            activity.SetTag("messaging.message.id", messageId.ToString());
            activity.SetTag("cotejo.outbox.attempt", attempt);
        }

        return activity;
    }
}
