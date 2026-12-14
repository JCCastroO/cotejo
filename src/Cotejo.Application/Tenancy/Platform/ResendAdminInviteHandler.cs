using Cotejo.Application.Abstractions.Telemetry;
using Cotejo.Application.Tenancy.Onboarding;
using Cotejo.Domain.Results;
using Cotejo.Domain.Tenancy;
using Mediator;
using Microsoft.Extensions.Logging;

namespace Cotejo.Application.Tenancy.Platform;

/// <summary>
/// Sends the tenant admin a new invite link (ADR-0014 section 7; the lifetime is <c>Onboarding:InviteLinkLifetime</c>, 72
/// hours by default). Allowed when the admin user exists, the onboarding request was not rejected, the tenant is not
/// Suspended, and the admin has not verified the e-mail yet. A Pending onboarding records the invite as sent, so a resumed
/// onboarding does not send a second one. Requested event first, then the identity-provider calls, then the completed
/// event; no transaction is open during a call.
/// </summary>
public sealed partial class ResendAdminInviteHandler(
    ITenantRepository tenants,
    IOnboardingRequestRepository requests,
    ITenantAdminProvisioner provisioner,
    TenantOperationAudit audit,
    TimeProvider clock,
    ILogger<ResendAdminInviteHandler> logger)
    : IRequestHandler<ResendAdminInviteCommand, Result>
{
    public async ValueTask<Result> Handle(ResendAdminInviteCommand command, CancellationToken cancellationToken)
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

        var operation = audit.Begin(TenantActions.ResendInvite, command.TenantId);
        var request = await requests.FindByTenantIdAsync(command.TenantId, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        if (request?.KeycloakUserId is null
            || request.Status == OnboardingRequestStatus.Rejected
            || tenant.Status == TenantStatus.Suspended)
        {
            return await audit.RecordRefusalAsync(operation, TenantErrors.InviteNotAvailable, cancellationToken).ConfigureAwait(false);
        }

        if (request.Status == OnboardingRequestStatus.Pending && request.LeaseUntil > now)
        {
            return await audit.RecordRefusalAsync(operation, TenantErrors.OnboardingInProgress, cancellationToken).ConfigureAwait(false);
        }

        var requested = await audit.RequestAsync(operation, cancellationToken).ConfigureAwait(false);
        if (requested.IsFailure)
        {
            return requested;
        }

        var outcome = await SendAsync(request, now, cancellationToken).ConfigureAwait(false);
        if (outcome.IsFailure && outcome.Error.Kind is ErrorKind.Unavailable or ErrorKind.Unexpected)
        {
            LogFailed(logger, operation.Action, outcome.Error.Code);
        }

        await audit.CompleteAsync(operation, outcome).ConfigureAwait(false);
        return outcome;
    }

    private async Task<Result> SendAsync(OnboardingRequest request, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var userId = request.KeycloakUserId!;
        var user = await provisioner.GetAsync(userId, cancellationToken).ConfigureAwait(false);
        if (user.IsFailure)
        {
            return MapProviderError(user.Error);
        }

        if (user.Value.EmailVerified)
        {
            return TenantErrors.AdminAlreadyVerified;
        }

        var sent = await provisioner.SendInviteAsync(userId, request.Id, cancellationToken).ConfigureAwait(false);
        if (sent.IsFailure)
        {
            return MapProviderError(sent.Error);
        }

        // Recorded with the completed event's commit; a resumed onboarding then does not invite a second time.
        request.MarkInviteSent(now);
        return Result.Success();
    }

    private static Error MapProviderError(Error error) => error.Kind switch
    {
        ErrorKind.Unavailable => error,
        ErrorKind.NotFound => TenantErrors.InviteNotAvailable,
        _ => Error.Unexpected(OnboardingErrors.IdentityFailedCode, "The invite could not be sent. Retry."),
    };

    [LoggerMessage(
        EventId = ApplicationLogEvents.TenantOperationFailed,
        Level = LogLevel.Warning,
        Message = "Tenant operation {Action} failed ({ErrorCode})")]
    private static partial void LogFailed(ILogger logger, string action, string errorCode);
}
