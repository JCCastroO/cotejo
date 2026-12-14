using Cotejo.Application.Abstractions.MultiTenancy;
using Cotejo.Domain.Results;

namespace Cotejo.Api.IntegrationTests.Infrastructure;

/// <summary>
/// The default <see cref="ITenantResolver"/> of <see cref="CotejoApiFactory"/>: accepts any tenant, so tests that are
/// not about the active-tenant check (issue #136) need no tenant rows. Tests of the check turn
/// <see cref="CotejoApiFactory.EnforceActiveTenant"/> on.
/// </summary>
internal sealed class AllowAnyTenantResolver : ITenantResolver
{
    public ValueTask<Result<Guid>> ResolveAsync(Guid claimedTenantId, ActorKind kind, CancellationToken cancellationToken) =>
        ValueTask.FromResult<Result<Guid>>(claimedTenantId);
}
