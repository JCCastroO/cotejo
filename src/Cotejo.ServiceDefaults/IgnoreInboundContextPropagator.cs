using System.Diagnostics;

namespace Cotejo.ServiceDefaults;

/// <summary>
/// ADR-0010 section 10 (O5): the <see cref="DistributedContextPropagator"/> given to ASP.NET Core hosting.
/// It never extracts a parent trace or baggage from inbound headers, so every inbound HTTP request starts a new
/// root trace, and the client value is not kept (no link, no tag). Injection still delegates to the inner
/// propagator. It is registered in DI only; the global <see cref="DistributedContextPropagator.Current"/> stays
/// untouched so outgoing <c>HttpClient</c> calls keep propagating our own context.
/// </summary>
internal sealed class IgnoreInboundContextPropagator(DistributedContextPropagator inner) : DistributedContextPropagator
{
    public override IReadOnlyCollection<string> Fields => inner.Fields;

    public override void Inject(Activity? activity, object? carrier, PropagatorSetterCallback? setter) =>
        inner.Inject(activity, carrier, setter);

    public override void ExtractTraceIdAndState(
        object? carrier, PropagatorGetterCallback? getter, out string? traceId, out string? traceState)
    {
        traceId = null;
        traceState = null;
    }

    public override IEnumerable<KeyValuePair<string, string?>>? ExtractBaggage(
        object? carrier, PropagatorGetterCallback? getter) => null;
}
