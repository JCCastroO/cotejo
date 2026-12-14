using Cotejo.Application.Abstractions.Persistence;
using Cotejo.Application.Abstractions.Telemetry;
using Cotejo.Application.Tenancy.Onboarding;
using Cotejo.Domain.Results;
using Cotejo.Domain.Tenancy;
using Mediator;
using Microsoft.Extensions.Logging;

namespace Cotejo.Application.Tenancy.Platform;

/// <summary>
/// Abandons a pending onboarding (ADR-0014 section 5): deletes the Keycloak user that onboarding created, marks the request
/// Rejected with <see cref="OnboardingErrors.AbandonedCode"/> and deletes the pending tenant to free its CNPJ.
/// </summary>
/// <remarks>
/// Order: refuse when the tenant is not Pending; take the request's lease (a resumed onboarding that is running wins:
/// <see cref="TenantErrors.OnboardingInProgress"/>); commit the requested event; delete the user (already gone counts as
/// done); then one transaction with the tenant delete, the request rejection and the completed event. No transaction is
/// open during the identity-provider call. A failure after the user was deleted is safe to retry: the delete then finds no
/// user. A Pending tenant whose request is already Rejected (<c>admin_email_taken</c>) has no user of ours, so only the
/// tenant is deleted.
/// </remarks>
public sealed partial class AbandonOnboardingHandler(
    ITenantRepository tenants,
    IOnboardingRequestRepository requests,
    ITenantAdminProvisioner provisioner,
    TenantOperationAudit audit,
    IUnitOfWork unitOfWork,
    TimeProvider clock,
    ILogger<AbandonOnboardingHandler> logger)
    : IRequestHandler<AbandonOnboardingCommand, Result>
{
    public async ValueTask<Result> Handle(AbandonOnboardingCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (command.TenantId == Guid.Empty)
        {
            return TenantErrors.IdInvalid;
        }

        var tenant = await tenants.GetByIdAsync(command.TenantId, cancellationToken).ConfigureAwait(false);
        if (tenant is null)
        {
            return TenantErrors.NotFound;
        }

        var operation = audit.Begin(TenantActions.AbandonOnboarding, command.TenantId);
        if (tenant.Status != TenantStatus.Pending)
        {
            return await audit.RecordRefusalAsync(operation, TenantErrors.NotPending, cancellationToken).ConfigureAwait(false);
        }

        var request = await requests.FindByTenantIdAsync(command.TenantId, cancellationToken).ConfigureAwait(false);
        if (request is { Status: OnboardingRequestStatus.Completed })
        {
            return await audit.RecordRefusalAsync(operation, TenantErrors.NotPending, cancellationToken).ConfigureAwait(false);
        }

        if (request is { Status: OnboardingRequestStatus.Pending }
            && !await requests.TryTakeLeaseAsync(request.Id, clock.GetUtcNow(), OnboardTenantHandler.LeaseDuration, cancellationToken)
                .ConfigureAwait(false))
        {
            return await audit.RecordRefusalAsync(operation, TenantErrors.OnboardingInProgress, cancellationToken).ConfigureAwait(false);
        }

        var requested = await audit.RequestAsync(operation, cancellationToken).ConfigureAwait(false);
        if (requested.IsFailure)
        {
            return requested;
        }

        if (request?.KeycloakUserId is { } userId)
        {
            var deleted = await provisioner.DeleteAsync(userId, request.Id, cancellationToken).ConfigureAwait(false);
            if (deleted.IsFailure && deleted.Error.Kind != ErrorKind.NotFound)
            {
                var failure = deleted.Error.Kind == ErrorKind.Unavailable
                    ? deleted.Error
                    : Error.Unexpected(OnboardingErrors.IdentityFailedCode, "The admin user could not be deleted. Retry.");
                LogFailed(logger, operation.Action, failure.Code);
                await audit.CompleteAsync(operation, failure).ConfigureAwait(false);
                return failure;
            }
        }

        var now = clock.GetUtcNow();
        tenants.Remove(tenant);
        request?.Reject(OnboardingErrors.AbandonedCode, now);
        audit.StageCompleted(operation, Result.Success());
        try
        {
            await unitOfWork.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The exception object is not logged: its message can echo data. The retry finds the user gone and finishes.
            LogFailed(logger, operation.Action, TenantErrors.PersistenceFailedCode);
            return Error.Unexpected(TenantErrors.PersistenceFailedCode, "The operation could not be recorded. Retry.");
        }

        return Result.Success();
    }

    [LoggerMessage(
        EventId = ApplicationLogEvents.TenantOperationFailed,
        Level = LogLevel.Warning,
        Message = "Tenant operation {Action} failed ({ErrorCode})")]
    private static partial void LogFailed(ILogger logger, string action, string errorCode);
}
