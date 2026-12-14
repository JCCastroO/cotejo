using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Tenancy.IntegrationEvents;
using Cotejo.Domain.Audit;
using Cotejo.Domain.Results;

namespace Cotejo.Application.Audit;

/// <summary>
/// The <c>audit.credential-operations</c> consumer (ADR-0013 section 7): turns each requested and completed
/// credential-operation event into an immutable <see cref="AuditEntry"/>. Idempotent: the dispatcher's guard
/// runs it once per event id, and the entry's id is the event id, so a replay cannot add a second row. A
/// requested event whose completion never arrives stays as it is; the read side reports its outcome as unknown.
/// </summary>
public sealed class CredentialOperationsConsumer(IAuditEntryRepository repository, TimeProvider timeProvider) :
    IIntegrationEventHandler<ApiCredentialOperationRequested>,
    IIntegrationEventHandler<ApiCredentialOperationCompleted>
{
    /// <inheritdoc />
    public string ConsumerName => AuditConsumerNames.CredentialOperations;

    /// <inheritdoc />
    public ValueTask<Result> HandleAsync(ApiCredentialOperationRequested integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return ValueTask.FromResult(Record(AuditEntry.Create(
            integrationEvent.EventId,
            integrationEvent.TenantId,
            integrationEvent.OperationId,
            AuditEntry.ApiCredentialCategory,
            AuditEntry.Requested,
            integrationEvent.Action,
            integrationEvent.ClientId,
            integrationEvent.ActorPrincipalType,
            integrationEvent.ActorSubject,
            actorClientId: null,
            outcome: null,
            errorCode: null,
            integrationEvent.OccurredAt,
            AuditTrace.CurrentTraceId(),
            timeProvider.GetUtcNow())));
    }

    /// <inheritdoc />
    public ValueTask<Result> HandleAsync(ApiCredentialOperationCompleted integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return ValueTask.FromResult(Record(AuditEntry.Create(
            integrationEvent.EventId,
            integrationEvent.TenantId,
            integrationEvent.OperationId,
            AuditEntry.ApiCredentialCategory,
            AuditEntry.Completed,
            integrationEvent.Action,
            integrationEvent.ClientId,
            integrationEvent.ActorPrincipalType,
            integrationEvent.ActorSubject,
            actorClientId: null,
            integrationEvent.Outcome,
            integrationEvent.ErrorCode,
            integrationEvent.OccurredAt,
            AuditTrace.CurrentTraceId(),
            timeProvider.GetUtcNow())));
    }

    private Result Record(Result<AuditEntry> entry)
    {
        if (entry.IsFailure)
        {
            return entry.Error;
        }

        repository.Add(entry.Value);
        return Result.Success();
    }
}
