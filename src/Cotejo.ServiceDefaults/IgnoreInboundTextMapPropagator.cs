using OpenTelemetry.Context.Propagation;

namespace Cotejo.ServiceDefaults;

/// <summary>
/// ADR-0010 section 10 (O5): the OpenTelemetry-side twin of <see cref="IgnoreInboundContextPropagator"/>. The OTel
/// ASP.NET Core instrumentation extracts the parent and baggage again with
/// <see cref="Propagators.DefaultTextMapPropagator"/> (and can recreate the server activity under the client's
/// trace), so replacing only the hosting propagator is not enough. <see cref="Extract{T}"/> returns the context it
/// was given, untouched; <see cref="Inject{T}"/> delegates, so outgoing propagation is unchanged.
/// </summary>
internal sealed class IgnoreInboundTextMapPropagator(TextMapPropagator inner) : TextMapPropagator
{
    public override ISet<string>? Fields => inner.Fields;

    public override PropagationContext Extract<T>(PropagationContext context, T carrier, Func<T, string, IEnumerable<string>?> getter) =>
        context;

    public override void Inject<T>(PropagationContext context, T carrier, Action<T, string, string> setter) =>
        inner.Inject(context, carrier, setter);
}
