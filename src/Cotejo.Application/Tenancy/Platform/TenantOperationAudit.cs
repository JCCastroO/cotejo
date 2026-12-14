using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Abstractions.MultiTenancy;
using Cotejo.Application.Abstractions.Persistence;
using Cotejo.Application.Abstractions.Telemetry;
using Cotejo.Application.Tenancy.IntegrationEvents;
using Cotejo.Domain.Abstractions;
using Cotejo.Domain.Results;
using Microsoft.Extensions.Logging;

namespace Cotejo.Application.Tenancy.Platform;

/// <summary>
/// Writes the intent and the outcome of a platform tenant lifecycle action through the outbox (ADR-0014 section 8,
/// ADR-0013 section 7, ADR-0008). The platform actor has no tenant context, which the outbox writer allows for a
/// <c>Platform</c> actor. Two ways to use it:
/// <list type="bullet">
/// <item>A database-only action (suspend, reactivate) stages both events with the status change and commits once:
/// <see cref="StageRequested"/>, <see cref="StageCompleted"/>.</item>
/// <item>An action that calls the identity provider commits <see cref="RequestAsync"/> first, calls, then commits
/// <see cref="CompleteAsync"/>, so no transaction is open during the call.</item>
/// </list>
/// Events carry the tenant id, the actor, the action, the outcome and the error code; never the CNPJ, legal name,
/// e-mail, names or any secret. Scoped.
/// </summary>
public sealed partial class TenantOperationAudit(
    IOutbox outbox,
    IUnitOfWork unitOfWork,
    ICurrentActor actor,
    TimeProvider clock,
    ILogger<TenantOperationAudit> logger)
{
    /// <summary>Outcome of an action that worked.</summary>
    public const string Succeeded = "succeeded";

    /// <summary>Outcome of an action that does not apply (not found, wrong status, already verified).</summary>
    public const string Rejected = "rejected";

    /// <summary>Outcome of an action the identity provider or the database failed.</summary>
    public const string Failed = "failed";

    private const string AggregateType = "Tenant";
    private const string UnknownClient = "unknown";

    /// <summary>Starts an operation; no I/O.</summary>
    public TenantOperation Begin(string action, Guid tenantId) => new(EntityId.New(clock), action, tenantId);

    /// <summary>Stages the requested event without committing.</summary>
    public void StageRequested(TenantOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        outbox.Enqueue(
            new TenantOperationRequested(
                EntityId.New(clock),
                clock.GetUtcNow(),
                operation.TenantId,
                operation.OperationId,
                operation.Action,
                PrincipalType(actor.Kind),
                actor.Subject,
                actor.ClientId ?? UnknownClient),
            AggregateType,
            operation.TenantId);
    }

    /// <summary>Stages the completed event for <paramref name="outcome"/> without committing.</summary>
    public void StageCompleted(TenantOperation operation, Result outcome)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(outcome);
        outbox.Enqueue(
            new TenantOperationCompleted(
                EntityId.New(clock),
                clock.GetUtcNow(),
                operation.TenantId,
                operation.OperationId,
                operation.Action,
                PrincipalType(actor.Kind),
                actor.Subject,
                actor.ClientId ?? UnknownClient,
                OutcomeOf(outcome),
                outcome.IsSuccess ? null : outcome.Error.Code),
            AggregateType,
            operation.TenantId);
    }

    /// <summary>
    /// Commits the requested event alone. On failure the caller must not call the identity provider: the result is an
    /// <see cref="ErrorKind.Unexpected"/> failure and one Error is logged.
    /// </summary>
    public async Task<Result> RequestAsync(TenantOperation operation, CancellationToken cancellationToken)
    {
        try
        {
            StageRequested(operation);
            await unitOfWork.CommitAsync(cancellationToken).ConfigureAwait(false);
            return Result.Success();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The exception object is not logged: its message can echo data.
            LogRequestedFailed(logger, operation.OperationId, operation.Action);
            return Error.Unexpected(TenantErrors.AuditUnavailableCode, "The operation could not be recorded.");
        }
    }

    /// <summary>
    /// Commits the completed event alone. Never throws and never changes the outcome: the provider action already
    /// happened, so a failed write is logged once at Error. It ignores the request's cancellation so a caller that
    /// disconnects after the provider call does not lose the audit.
    /// </summary>
    public async Task CompleteAsync(TenantOperation operation, Result outcome)
    {
        try
        {
            StageCompleted(operation, outcome);
            await unitOfWork.CommitAsync(CancellationToken.None).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The completed event must never change the outcome of an action that already happened.
        catch (Exception)
#pragma warning restore CA1031
        {
            LogCompletedFailed(logger, operation.OperationId, operation.Action);
        }
    }

    /// <summary>
    /// Commits both events in one transaction for an action refused before any side effect (wrong status, nothing to
    /// resend), outcome <c>rejected</c>. Returns <paramref name="refusal"/>, or an audit failure when the events cannot
    /// be written.
    /// </summary>
    public async Task<Result> RecordRefusalAsync(TenantOperation operation, Error refusal, CancellationToken cancellationToken)
    {
        try
        {
            StageRequested(operation);
            StageCompleted(operation, refusal);
            await unitOfWork.CommitAsync(cancellationToken).ConfigureAwait(false);
            return refusal;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogRequestedFailed(logger, operation.OperationId, operation.Action);
            return Error.Unexpected(TenantErrors.AuditUnavailableCode, "The operation could not be recorded.");
        }
    }

    private static string OutcomeOf(Result outcome) =>
        outcome.IsSuccess
            ? Succeeded
            : outcome.Error.Kind is ErrorKind.Unavailable or ErrorKind.Unexpected ? Failed : Rejected;

    private static string PrincipalType(ActorKind kind) => kind switch
    {
        ActorKind.User => "user",
        ActorKind.Service => "service",
        ActorKind.Platform => "platform",
        _ => throw new InvalidOperationException("The actor kind is not defined."),
    };

    [LoggerMessage(
        EventId = ApplicationLogEvents.TenantOperationRequestedEventFailed,
        Level = LogLevel.Error,
        Message = "The requested audit event of tenant operation {OperationId} ({Action}) could not be written; the operation was not attempted")]
    private static partial void LogRequestedFailed(ILogger logger, Guid operationId, string action);

    [LoggerMessage(
        EventId = ApplicationLogEvents.TenantOperationCompletedEventFailed,
        Level = LogLevel.Error,
        Message = "The completed audit event of tenant operation {OperationId} ({Action}) could not be written; the action stands, outcome unknown in the audit trail")]
    private static partial void LogCompletedFailed(ILogger logger, Guid operationId, string action);
}
