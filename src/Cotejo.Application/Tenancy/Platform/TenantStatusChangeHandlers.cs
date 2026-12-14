using Cotejo.Application.Abstractions.Persistence;
using Cotejo.Application.Abstractions.Telemetry;
using Cotejo.Domain.Results;
using Cotejo.Domain.Tenancy;
using Mediator;
using Microsoft.Extensions.Logging;

namespace Cotejo.Application.Tenancy.Platform;

/// <summary>
/// Suspends a tenant: the status change, the requested event and the completed event are one transaction, since no
/// identity-provider call is involved. A refused transition (not Active) is still audited, with outcome <c>rejected</c>.
/// No cache call is needed: the active-tenant check notices within its TTL (ADR-0014 section 11).
/// </summary>
public sealed class SuspendTenantHandler(ITenantRepository tenants, TenantOperationAudit audit, IUnitOfWork unitOfWork, ILogger<SuspendTenantHandler> logger)
    : IRequestHandler<SuspendTenantCommand, Result>
{
    public ValueTask<Result> Handle(SuspendTenantCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return TenantStatusChange.RunAsync(
            request.TenantId, TenantActions.Suspend, tenants, audit, unitOfWork, logger, tenant => tenant.Suspend(), cancellationToken);
    }
}

/// <summary>Reactivates a Suspended tenant; same transaction shape as <see cref="SuspendTenantHandler"/>.</summary>
public sealed class ReactivateTenantHandler(ITenantRepository tenants, TenantOperationAudit audit, IUnitOfWork unitOfWork, ILogger<ReactivateTenantHandler> logger)
    : IRequestHandler<ReactivateTenantCommand, Result>
{
    public ValueTask<Result> Handle(ReactivateTenantCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return TenantStatusChange.RunAsync(
            request.TenantId, TenantActions.Reactivate, tenants, audit, unitOfWork, logger, tenant => tenant.Reactivate(), cancellationToken);
    }
}

internal static partial class TenantStatusChange
{
    public static async ValueTask<Result> RunAsync(
        Guid tenantId,
        string action,
        ITenantRepository tenants,
        TenantOperationAudit audit,
        IUnitOfWork unitOfWork,
        ILogger logger,
        Func<Tenant, Result> transition,
        CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty)
        {
            return TenantErrors.IdInvalid;
        }

        var tenant = await tenants.GetByIdAsync(tenantId, cancellationToken).ConfigureAwait(false);
        if (tenant is null)
        {
            return TenantErrors.NotFound;
        }

        var operation = audit.Begin(action, tenantId);
        var outcome = transition(tenant);
        audit.StageRequested(operation);
        audit.StageCompleted(operation, outcome);

        try
        {
            await unitOfWork.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The exception object is not logged: its message can echo data.
            LogFailed(logger, action, TenantErrors.PersistenceFailedCode);
            return Error.Unexpected(TenantErrors.PersistenceFailedCode, "The operation could not be recorded.");
        }

        return outcome;
    }

    [LoggerMessage(
        EventId = ApplicationLogEvents.TenantOperationFailed,
        Level = LogLevel.Warning,
        Message = "Tenant operation {Action} failed ({ErrorCode})")]
    private static partial void LogFailed(ILogger logger, string action, string errorCode);
}
