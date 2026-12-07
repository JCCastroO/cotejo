namespace Cotejo.Application.Abstractions.MultiTenancy;

/// <summary>Write side of <see cref="ICurrentActor"/>, for the Api edge and for tests only (ADR-0012 section 1).</summary>
public interface ICurrentActorSetter
{
    /// <summary>
    /// Sets the actor of the scope, once. Throws <see cref="ArgumentException"/> for an empty subject or an undefined
    /// kind, and <see cref="InvalidOperationException"/> when an actor was already set.
    /// </summary>
    void Set(ActorKind kind, string subject, string? clientId);
}
