using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Tenancy.IntegrationEvents;
using Cotejo.Domain.Audit;
using Cotejo.Domain.Results;

namespace Cotejo.Application.Audit;

/// <summary>
/// The <c>audit.tenant-onboarding</c> consumer (ADR-0014 section 8): stores the requested and completed
/// onboarding events with the platform actor fields (principal type, <c>sub</c>, client id). Same append-only
/// trail, one-year minimum retention and no tenant access as the credential entries, including for the tenant
/// the event names. The events never carry the CNPJ, the legal name or the admin's data, so neither does the trail.
/// </summary>
public sealed class TenantOnboardingConsumer(IAuditEntryRepository repository, TimeProvider timeProvider) :
    IIntegrationEventHandler<TenantOnboardingRequested>,
    IIntegrationEventHandler<TenantOnboardingCompleted>
{
    /// <summary>The <see cref="AuditEntry.Action"/> of an onboarding.</summary>
    public const string OnboardAction = "onboard";

    /// <inheritdoc />
    public string ConsumerName => AuditConsumerNames.TenantOnboarding;

    /// <inheritdoc />
    public ValueTask<Result> HandleAsync(TenantOnboardingRequested integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return ValueTask.FromResult(Record(AuditEntry.Create(
            integrationEvent.EventId,
            integrationEvent.TenantId,
            integrationEvent.OperationId,
            AuditEntry.TenantOnboardingCategory,
            AuditEntry.Requested,
            OnboardAction,
            clientId: null,
            integrationEvent.ActorPrincipalType,
            integrationEvent.ActorSubject,
            integrationEvent.ActorClientId,
            outcome: null,
            errorCode: null,
            integrationEvent.OccurredAt,
            AuditTrace.CurrentTraceId(),
            timeProvider.GetUtcNow())));
    }

    /// <inheritdoc />
    public ValueTask<Result> HandleAsync(TenantOnboardingCompleted integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return ValueTask.FromResult(Record(AuditEntry.Create(
            integrationEvent.EventId,
            integrationEvent.TenantId,
            integrationEvent.OperationId,
            AuditEntry.TenantOnboardingCategory,
            AuditEntry.Completed,
            OnboardAction,
            clientId: null,
            integrationEvent.ActorPrincipalType,
            integrationEvent.ActorSubject,
            integrationEvent.ActorClientId,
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
