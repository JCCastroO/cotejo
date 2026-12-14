using System.Net.Mail;
using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Abstractions.MultiTenancy;
using Cotejo.Application.Abstractions.Persistence;
using Cotejo.Application.Abstractions.Telemetry;
using Cotejo.Application.Tenancy.IntegrationEvents;
using Cotejo.Application.Tenancy.Onboarding;
using Cotejo.Domain.Abstractions;
using Cotejo.Domain.Results;
using Cotejo.Domain.Tenancy;
using Mediator;
using Microsoft.Extensions.Logging;

namespace Cotejo.Application.Tenancy.Platform;

/// <summary>
/// Runs the onboarding state machine of ADR-0014 section 5 for a platform caller. No database transaction is open during
/// an identity-provider call: each commit is its own short transaction through <see cref="IUnitOfWork"/>.
/// </summary>
/// <remarks>
/// <list type="number">
/// <item>Idempotency check, then CNPJ check, then transaction 1: request Pending, Tenant Pending and the requested event.
/// A taken CNPJ, found by the check or by the unique index when two calls race, rejects the request without any
/// identity-provider call.</item>
/// <item>Create or adopt the admin user; its id is stored.</item>
/// <item>Assign <c>tenant-admin</c>.</item>
/// <item>Send the invite once; <c>invite_sent_at</c> is stored.</item>
/// <item>Transaction 2: Tenant Active, request Completed, onboarded and completed events.</item>
/// </list>
/// There is no compensation. A failure in steps 2 to 5 leaves the request Pending and the call fails; a retry with the same
/// key resumes at the first unfinished step once the lease has expired. The invite is at-least-once only if the database
/// fails right after the provider sent it; it is never sent twice otherwise. Events and logs never carry the CNPJ, legal
/// name, e-mail, names or key.
/// </remarks>
public sealed partial class OnboardTenantHandler(
    ITenantRepository tenants,
    IOnboardingRequestRepository requests,
    ITenantAdminProvisioner provisioner,
    IOutbox outbox,
    IUnitOfWork unitOfWork,
    ICurrentActor actor,
    TimeProvider clock,
    ILogger<OnboardTenantHandler> logger)
    : IRequestHandler<OnboardTenantCommand, Result<OnboardTenantResult>>
{
    /// <summary>How long an attempt owns a Pending request before another call may resume it.</summary>
    public static readonly TimeSpan LeaseDuration = TimeSpan.FromSeconds(60);

    private const string AggregateType = "OnboardingRequest";
    private const int EmailMaxLength = 254;
    private const int AdminNameMaxLength = 100;

    public async ValueTask<Result<OnboardTenantResult>> Handle(OnboardTenantCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var validated = Validate(command);
        if (validated.IsFailure)
        {
            return validated.Error;
        }

        var input = validated.Value;
        var caller = actor.ClientId;
        if (string.IsNullOrWhiteSpace(caller) || caller.Length > OnboardingRequest.CallerClientIdMaxLength)
        {
            return Error.Validation(OnboardingRequest.CallerInvalidCode, "The caller client id is required.");
        }

        // 1a. Idempotency check, before the CNPJ check: a replayed Completed request never gets cnpj_taken for itself.
        var existing = await requests.FindAsync(caller, input.IdempotencyKey, cancellationToken).ConfigureAwait(false);
        var decision = OnboardingIdempotency.Decide(existing, input.Hash, clock.GetUtcNow());
        switch (decision.Outcome)
        {
            case OnboardingIdempotencyOutcome.KeyReused:
            case OnboardingIdempotencyOutcome.InProgress:
                return decision.Error!;
            case OnboardingIdempotencyOutcome.Replay:
                return existing!.Status == OnboardingRequestStatus.Completed
                    ? new OnboardTenantResult(existing.TenantId, Replayed: true)
                    : OnboardingErrors.FromRejectionCode(existing.LastErrorCode);
            case OnboardingIdempotencyOutcome.Resume:
                return await ResumeAsync(existing!, input, cancellationToken).ConfigureAwait(false);
            default:
                return await StartAsync(caller, input, cancellationToken).ConfigureAwait(false);
        }
    }

    private static Result<OnboardingInput> Validate(OnboardTenantCommand command)
    {
        if (!OnboardingRequest.IsValidKey(command.IdempotencyKey))
        {
            return Error.Validation(
                OnboardingRequest.KeyInvalidCode,
                $"The Idempotency-Key must have 1 to {OnboardingRequest.KeyMaxLength} printable ASCII characters.");
        }

        var legalName = command.LegalName?.Trim() ?? string.Empty;
        if (legalName.Length is 0 or > Tenant.LegalNameMaxLength)
        {
            return Error.Validation(
                Tenant.LegalNameInvalidCode,
                $"The legal name is required and must have up to {Tenant.LegalNameMaxLength} characters.");
        }

        var cnpj = Cnpj.Create(command.Cnpj);
        if (cnpj.IsFailure)
        {
            return cnpj.Error;
        }

        var email = command.AdminEmail?.Trim() ?? string.Empty;
        if (!IsValidEmail(email))
        {
            return Error.Validation(OnboardingErrors.AdminEmailInvalidCode, "The admin e-mail is not valid.");
        }

        var firstName = command.AdminFirstName?.Trim() ?? string.Empty;
        var lastName = command.AdminLastName?.Trim() ?? string.Empty;
        if (firstName.Length is 0 or > AdminNameMaxLength || lastName.Length is 0 or > AdminNameMaxLength)
        {
            return Error.Validation(
                OnboardingErrors.AdminNameInvalidCode,
                $"The admin first and last names are required and must have up to {AdminNameMaxLength} characters.");
        }

        var hash = OnboardingRequestHash.Compute(legalName, cnpj.Value, email, firstName, lastName);
        return new OnboardingInput(command.IdempotencyKey!, legalName, cnpj.Value, email.ToLowerInvariant(), firstName, lastName, hash);
    }

    private static bool IsValidEmail(string email) =>
        email.Length is > 0 and <= EmailMaxLength
        && !email.Any(char.IsWhiteSpace)
        && MailAddress.TryCreate(email, out var parsed)
        && string.Equals(parsed.Address, email, StringComparison.Ordinal);

    private async Task<Result<OnboardTenantResult>> StartAsync(string caller, OnboardingInput input, CancellationToken cancellationToken)
    {
        // 1b. CNPJ check, before any identity-provider call.
        if (await tenants.FindByCnpjAsync(input.Cnpj, cancellationToken).ConfigureAwait(false) is not null)
        {
            return await RejectInStepOneAsync(caller, input, OnboardingErrors.CnpjTaken, cancellationToken).ConfigureAwait(false);
        }

        // 1c. Transaction 1: request Pending, Tenant Pending, requested event.
        var now = clock.GetUtcNow();
        var request = NewRequest(caller, input, now);
        var tenant = Tenant.Create(request.TenantId, input.LegalName, input.Cnpj, now).Value;
        requests.Add(request);
        tenants.Add(tenant);
        outbox.Enqueue(Requested(request, caller, now), AggregateType, request.Id);

        try
        {
            await unitOfWork.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (UniqueConstraintViolationException violation)
            when (violation.ConstraintName == ITenantRepository.CnpjUniqueConstraintName)
        {
            // Another call took the CNPJ between the check and the insert. The violation rolled the transaction back:
            // record the rejection in a new one.
            return await RejectInStepOneAsync(caller, input, OnboardingErrors.CnpjTaken, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Any other 23505 (a key already used by a concurrent call, for example) is Unexpected, like any other failure.
            LogStepFailed(logger, 1, OnboardingErrors.PersistenceFailedCode);
            return Error.Unexpected(OnboardingErrors.PersistenceFailedCode, "The onboarding request could not be recorded.");
        }

        return await RunStepsAsync(request, tenant, input, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Result<OnboardTenantResult>> ResumeAsync(
        OnboardingRequest request, OnboardingInput input, CancellationToken cancellationToken)
    {
        if (!await requests.TryTakeLeaseAsync(request.Id, clock.GetUtcNow(), LeaseDuration, cancellationToken).ConfigureAwait(false))
        {
            // A concurrent call took the lease first.
            return Error.Conflict(OnboardingIdempotency.InProgressCode, "The onboarding request is still being processed. Retry later.");
        }

        var tenant = await tenants.GetByIdAsync(request.TenantId, cancellationToken).ConfigureAwait(false);
        if (tenant is null)
        {
            LogStepFailed(logger, 1, OnboardingErrors.TenantMissingCode);
            return Error.Unexpected(OnboardingErrors.TenantMissingCode, "The pending tenant of the onboarding request is missing.");
        }

        return await RunStepsAsync(request, tenant, input, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Result<OnboardTenantResult>> RunStepsAsync(
        OnboardingRequest request, Tenant tenant, OnboardingInput input, CancellationToken cancellationToken)
    {
        // 2. Create or adopt the admin user.
        if (request.KeycloakUserId is null)
        {
            var user = await provisioner.CreateOrAdoptAsync(
                new TenantAdminRequest(request.TenantId, request.Id, input.Email, input.FirstName, input.LastName),
                cancellationToken).ConfigureAwait(false);
            if (user.IsFailure)
            {
                // The pending tenant stays Pending and keeps its CNPJ until the abandon follow-up.
                return user.Error is { Kind: ErrorKind.Conflict, Code: OnboardingErrors.AdminEmailTakenCode }
                    ? await RejectPendingAsync(request, OnboardingErrors.AdminEmailTaken, cancellationToken).ConfigureAwait(false)
                    : StepFailed(2, user.Error);
            }

            request.RecordKeycloakUser(user.Value.UserId);
            if (await TryCommitAsync(2, cancellationToken).ConfigureAwait(false) is { } error)
            {
                return error;
            }
        }

        // 3. Assign tenant-admin (repeating it has no further effect).
        var assigned = await provisioner.AssignTenantAdminRoleAsync(request.KeycloakUserId!, request.Id, cancellationToken)
            .ConfigureAwait(false);
        if (assigned.IsFailure)
        {
            return StepFailed(3, assigned.Error);
        }

        // 4. Send the invite once.
        if (request.InviteSentAt is null)
        {
            var invited = await provisioner.SendInviteAsync(request.KeycloakUserId!, request.Id, cancellationToken)
                .ConfigureAwait(false);
            if (invited.IsFailure)
            {
                return StepFailed(4, invited.Error);
            }

            request.MarkInviteSent(clock.GetUtcNow());
            if (await TryCommitAsync(4, cancellationToken).ConfigureAwait(false) is { } error)
            {
                return error;
            }
        }

        // 5. Transaction 2: Tenant Active, request Completed, onboarded and completed events.
        var now = clock.GetUtcNow();
        var activated = tenant.Activate(now);
        if (activated.IsFailure)
        {
            return StepFailed(5, activated.Error);
        }

        request.Complete(now);
        outbox.Enqueue(
            new TenantOnboarded(EntityId.New(clock), now, request.TenantId, "active"), AggregateType, request.Id);
        outbox.Enqueue(Completed(request, now, "succeeded", errorCode: null), AggregateType, request.Id);
        if (await TryCommitAsync(5, cancellationToken).ConfigureAwait(false) is { } failure)
        {
            return failure;
        }

        return new OnboardTenantResult(request.TenantId, Replayed: false);
    }

    // The rejection of step 1: the request is born Rejected and the tenant id never becomes a Tenant.
    private async Task<Result<OnboardTenantResult>> RejectInStepOneAsync(
        string caller, OnboardingInput input, Error error, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var request = NewRequest(caller, input, now);
        request.Reject(error.Code, now);
        requests.Add(request);
        outbox.Enqueue(Requested(request, caller, now), AggregateType, request.Id);
        outbox.Enqueue(Completed(request, now, "rejected", error.Code), AggregateType, request.Id);

        return await TryCommitAsync(1, cancellationToken).ConfigureAwait(false) is { } failure ? failure : error;
    }

    // A rejection after step 1: the request ends Rejected; the Tenant is not touched.
    private async Task<Result<OnboardTenantResult>> RejectPendingAsync(
        OnboardingRequest request, Error error, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        request.Reject(error.Code, now);
        outbox.Enqueue(Completed(request, now, "rejected", error.Code), AggregateType, request.Id);

        return await TryCommitAsync(2, cancellationToken).ConfigureAwait(false) is { } failure ? failure : error;
    }

    private async Task<Error?> TryCommitAsync(int step, CancellationToken cancellationToken)
    {
        try
        {
            await unitOfWork.CommitAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The exception object is not logged: its message can echo data.
            LogStepFailed(logger, step, OnboardingErrors.PersistenceFailedCode);
            return Error.Unexpected(OnboardingErrors.PersistenceFailedCode, "The onboarding progress could not be recorded.");
        }
    }

    // No compensation: the request stays Pending and a retry with the same key resumes.
    private Error StepFailed(int step, Error error)
    {
        var mapped = error.Kind == ErrorKind.Unavailable
            ? error
            : Error.Unexpected(OnboardingErrors.IdentityFailedCode, "An onboarding step failed. Retry with the same Idempotency-Key.");
        LogStepFailed(logger, step, mapped.Code);
        return mapped;
    }

    private OnboardingRequest NewRequest(string caller, OnboardingInput input, DateTimeOffset now) =>
        OnboardingRequest.Start(
            EntityId.New(clock), caller, input.IdempotencyKey, input.Hash, EntityId.New(clock), now, LeaseDuration).Value;

    private TenantOnboardingRequested Requested(OnboardingRequest request, string caller, DateTimeOffset now) =>
        new(EntityId.New(clock), now, request.TenantId, request.Id, PrincipalType(), actor.Subject, caller);

    private TenantOnboardingCompleted Completed(OnboardingRequest request, DateTimeOffset now, string outcome, string? errorCode) =>
        new(EntityId.New(clock), now, request.TenantId, request.Id, PrincipalType(), actor.Subject, actor.ClientId!, outcome, errorCode);

    private string PrincipalType() => actor.Kind switch
    {
        ActorKind.User => "user",
        ActorKind.Service => "service",
        ActorKind.Platform => "platform",
        _ => throw new InvalidOperationException("The actor kind is not defined."),
    };

    [LoggerMessage(
        EventId = ApplicationLogEvents.OnboardingStepFailed,
        Level = LogLevel.Warning,
        Message = "Onboarding step {Step} failed ({ErrorCode}); the request stays Pending and resumes when retried with the same key")]
    private static partial void LogStepFailed(ILogger logger, int step, string errorCode);

    private sealed record OnboardingInput(
        string IdempotencyKey,
        string LegalName,
        Cnpj Cnpj,
        string Email,
        string FirstName,
        string LastName,
        OnboardingRequestHash Hash);
}
