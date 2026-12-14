using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Abstractions.MultiTenancy;
using Cotejo.Application.Abstractions.Persistence;
using Cotejo.Application.Tenancy.ApiCredentials;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cotejo.Identity.IntegrationTests;

/// <summary>An <see cref="ApiCredentialAudit"/> over discarding fakes: these tests exercise Keycloak, not the outbox (issue #133 has its own tests).</summary>
internal static class NoopAudit
{
    public static ApiCredentialAudit For(ITenantContext tenant) =>
        new(new DiscardingOutbox(), new DiscardingUnitOfWork(), tenant, new TestActor(), TimeProvider.System, NullLogger<ApiCredentialAudit>.Instance);

    private sealed class DiscardingOutbox : IOutbox
    {
        public void Enqueue(IIntegrationEvent evt, string aggregateType, Guid aggregateId)
        {
        }
    }

    private sealed class DiscardingUnitOfWork : IUnitOfWork
    {
        public Task CommitAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class TestActor : ICurrentActor
    {
        public ActorKind Kind => ActorKind.User;

        public string Subject => "test-subject";

        public string? ClientId => null;
    }
}
