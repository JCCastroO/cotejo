using Cotejo.Application.Abstractions.MultiTenancy;

namespace Cotejo.Data.IntegrationTests.Messaging.Fixtures;

/// <summary>An <see cref="ITenantContext"/> with a fixed tenant, or none.</summary>
public sealed class FixedTenantContext(Guid? tenantId) : ITenantContext
{
    public Guid TenantId =>
        tenantId ?? throw new InvalidOperationException("No tenant was resolved for this scope.");

    public bool TryGetTenantId(out Guid resolved)
    {
        resolved = tenantId.GetValueOrDefault();
        return tenantId.HasValue;
    }
}

/// <summary>An <see cref="ICurrentActor"/> of a fixed kind, or none (every member throws, like the real holder).</summary>
public sealed class FixedActor(ActorKind? kind) : ICurrentActor
{
    public ActorKind Kind => kind ?? throw new InvalidOperationException("No actor was resolved for this scope.");

    public string Subject => kind is null ? throw new InvalidOperationException("No actor was resolved for this scope.") : "test-subject";

    public string? ClientId => null;
}
