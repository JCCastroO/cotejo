using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Abstractions.Telemetry;

namespace Cotejo.Application.Tenancy.IntegrationEvents;

/// <summary>
/// Outcome: the onboarding request ended (ADR-0014 section 8). Registered as
/// <c>tenancy.tenant-onboarding-completed.v1</c>; written once, when the request becomes Completed or Rejected. A
/// failure that leaves the request Pending writes none. Carries no CNPJ, legal name, e-mail, names, idempotency key or
/// secret.
/// </summary>
/// <param name="EventId">Unique id of this event (UUID v7).</param>
/// <param name="OccurredAt">When the request ended (UTC).</param>
/// <param name="TenantId">The tenant id Cotejo generated; for a rejection in step 1 it never becomes a tenant.</param>
/// <param name="OperationId">The onboarding request id of the matching requested event.</param>
/// <param name="ActorPrincipalType"><c>platform</c>.</param>
/// <param name="ActorSubject">The <c>sub</c> of the caller. Personal data.</param>
/// <param name="ActorClientId">The back-office client that called (<c>azp</c>).</param>
/// <param name="Outcome"><c>succeeded</c> or <c>rejected</c>.</param>
/// <param name="ErrorCode">The Cotejo error code of a rejected outcome; <see langword="null"/> on success.</param>
public sealed record TenantOnboardingCompleted(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid TenantId,
    Guid OperationId,
    string ActorPrincipalType,
    [property: Personal] string ActorSubject,
    string ActorClientId,
    string Outcome,
    string? ErrorCode) : IIntegrationEvent;
