using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Abstractions.MultiTenancy;
using Cotejo.Application.Abstractions.Persistence;
using Cotejo.Application.Tenancy.IntegrationEvents;
using Cotejo.Domain.Abstractions;
using Cotejo.Domain.Results;
using Microsoft.Extensions.Logging;

namespace Cotejo.Application.Tenancy.ApiCredentials;

/// <summary>
/// Writes the intent and the outcome of a credential operation through the outbox (ADR-0013 section 7, ADR-0008). Each
/// event is committed in its own short transaction through <see cref="IUnitOfWork"/>, so no transaction is open while
/// the identity provider is called. The handlers call <see cref="RequestAsync"/> before the provider and
/// <see cref="CompleteAsync"/> after it. Scoped.
/// </summary>
/// <remarks>
/// Events carry the tenant, the actor, the client id, the action, the outcome and the time; never a secret, token or
/// label. The same pattern (stage with <see cref="IOutbox"/>, commit with <see cref="IUnitOfWork"/>, around a call that
/// cannot be inside a transaction) is what other platform-driven flows reuse.
/// </remarks>
public sealed partial class ApiCredentialAudit(
    IOutbox outbox,
    IUnitOfWork unitOfWork,
    ITenantContext tenant,
    ICurrentActor actor,
    TimeProvider clock,
    ILogger<ApiCredentialAudit> logger)
{
    /// <summary>The <c>ErrorCode</c> returned when the requested event cannot be written (mapped to 500).</summary>
    public const string AuditUnavailableCode = "api_credentials.audit_unavailable";

    private const string AggregateType = "ApiCredential";

    /// <summary>
    /// Commits the <c>requested</c> event. On failure the caller must not call the identity provider: the result is an
    /// <see cref="ErrorKind.Unexpected"/> failure and one Error is logged.
    /// </summary>
    public async Task<Result<ApiCredentialOperation>> RequestAsync(
        string action, string clientId, CancellationToken cancellationToken)
    {
        var operation = new ApiCredentialOperation(EntityId.New(clock), action, clientId);
        try
        {
            outbox.Enqueue(
                new ApiCredentialOperationRequested(
                    EntityId.New(clock),
                    clock.GetUtcNow(),
                    tenant.TenantId,
                    operation.OperationId,
                    action,
                    clientId,
                    actor.Subject,
                    PrincipalType(actor.Kind)),
                AggregateType,
                operation.OperationId);
            await unitOfWork.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The exception object is not logged: its message can echo data. Only the ids below are.
            LogRequestedFailed(logger, operation.OperationId, action, clientId);
            return Error.Unexpected(AuditUnavailableCode, "The operation could not be recorded.");
        }

        return operation;
    }

    /// <summary>
    /// Commits the <c>completed</c> event for <paramref name="outcome"/>. Never throws and never changes the outcome:
    /// the provider action already happened and cannot be undone, so a failed write is logged once at Error and the
    /// audit trail shows a requested event with no completed one (outcome unknown). It does not observe the request's
    /// cancellation: a caller that disconnects after the provider call must not lose the audit.
    /// </summary>
    public async Task CompleteAsync(ApiCredentialOperation operation, Result outcome)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(outcome);

        try
        {
            outbox.Enqueue(
                new ApiCredentialOperationCompleted(
                    EntityId.New(clock),
                    clock.GetUtcNow(),
                    tenant.TenantId,
                    operation.OperationId,
                    operation.Action,
                    operation.ClientId,
                    actor.Subject,
                    PrincipalType(actor.Kind),
                    outcome.IsSuccess ? ApiCredentialAuditValues.Succeeded : ApiCredentialAuditValues.Failed,
                    outcome.IsSuccess ? null : outcome.Error.Code),
                AggregateType,
                operation.OperationId);
            await unitOfWork.CommitAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            LogCompletedFailed(logger, operation.OperationId, operation.Action, operation.ClientId);
        }
    }

    private static string PrincipalType(ActorKind kind) => kind switch
    {
        ActorKind.User => "user",
        ActorKind.Service => "service",
        ActorKind.Platform => "platform",
        _ => throw new InvalidOperationException("The actor kind is not defined."),
    };

    [LoggerMessage(
        EventId = Abstractions.Telemetry.ApplicationLogEvents.ApiCredentialRequestedEventFailed,
        Level = LogLevel.Error,
        Message = "The requested audit event of credential operation {OperationId} ({Action}) for client {ClientId} could not be written; the provider was not called")]
    private static partial void LogRequestedFailed(ILogger logger, Guid operationId, string action, string clientId);

    [LoggerMessage(
        EventId = Abstractions.Telemetry.ApplicationLogEvents.ApiCredentialCompletedEventFailed,
        Level = LogLevel.Error,
        Message = "The completed audit event of credential operation {OperationId} ({Action}) for client {ClientId} could not be written; the provider action stands, outcome unknown in the audit trail")]
    private static partial void LogCompletedFailed(ILogger logger, Guid operationId, string action, string clientId);
}
