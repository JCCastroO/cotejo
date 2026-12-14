using Cotejo.Application.Abstractions.MultiTenancy;
using Cotejo.Application.Abstractions.Telemetry;
using Cotejo.Domain.Results;
using Cotejo.Domain.Tenancy;
using Microsoft.Extensions.Logging;

namespace Cotejo.Application.Tenancy.Resolution;

/// <summary>
/// <see cref="ITenantResolver"/> of issue #136 (ADR-0014 sections 10 and 11): the token's tenant must be an
/// <see cref="TenantStatus.Active"/> <see cref="Tenant"/>. Unknown, <c>Pending</c> and <c>Suspended</c> give
/// <see cref="ITenantResolver.TenantInactiveCode"/>, for user and service tokens alike. A platform actor is not
/// checked (it carries no tenant). Lookups go through <see cref="TenantStatusCache"/>; if the registry cannot be read
/// the result is <see cref="ErrorKind.Unavailable"/> (fail closed). The tenant id is never logged.
/// </summary>
public sealed partial class ActiveTenantResolver(
    ITenantRepository tenants,
    TenantStatusCache cache,
    ILogger<ActiveTenantResolver> logger) : ITenantResolver
{
    private static readonly Error Inactive = Error.NotFound(
        ITenantResolver.TenantInactiveCode, "The tenant of the token is not active.");

    private static readonly Error Unavailable = Error.Unavailable(
        ITenantResolver.TenantRegistryUnavailableCode, "The tenant registry is unavailable.");

    public async ValueTask<Result<Guid>> ResolveAsync(Guid claimedTenantId, ActorKind kind, CancellationToken cancellationToken)
    {
        if (kind == ActorKind.Platform)
        {
            return claimedTenantId;
        }

        if (cache.TryGet(claimedTenantId, out var cachedActive))
        {
            return cachedActive ? claimedTenantId : Inactive;
        }

        Tenant? tenant;
        try
        {
            tenant = await tenants.GetByIdAsync(claimedTenantId, cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Any failure of the registry read must fail closed with 503, not escape as a 500.
        catch (Exception exception) when (exception is not OperationCanceledException)
#pragma warning restore CA1031
        {
            // Only the exception type: its message may carry connection details.
            LogLookupFailed(logger, exception.GetType().Name);
            return Unavailable;
        }

        var active = tenant?.Status == TenantStatus.Active;
        cache.Set(claimedTenantId, active);
        return active ? claimedTenantId : Inactive;
    }

    [LoggerMessage(
        EventId = ApplicationLogEvents.TenantLookupFailed,
        Level = LogLevel.Error,
        Message = "The tenant registry could not be read ({ExceptionType}); the request is refused")]
    private static partial void LogLookupFailed(ILogger logger, string exceptionType);
}
