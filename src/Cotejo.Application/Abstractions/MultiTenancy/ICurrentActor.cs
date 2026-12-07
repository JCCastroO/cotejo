namespace Cotejo.Application.Abstractions.MultiTenancy;

/// <summary>
/// The caller of the current DI scope (ADR-0012 section 1, ADR-0014 section 2): kind, <c>sub</c> and <c>azp</c>.
/// A separate accessor from <see cref="ITenantContext"/>, so a platform request has an actor and no tenant.
/// Every member throws <see cref="InvalidOperationException"/> when the scope has no actor (fail closed).
/// <see cref="Subject"/> is Personal data (ADR-0010 section 10): log it only with <c>[Personal]</c>.
/// </summary>
public interface ICurrentActor
{
    /// <summary>The kind of principal.</summary>
    ActorKind Kind { get; }

    /// <summary>The <c>sub</c> claim. Personal.</summary>
    string Subject { get; }

    /// <summary>The <c>azp</c> claim (the client that obtained the token), or <see langword="null"/> when the token has none.</summary>
    string? ClientId { get; }
}
