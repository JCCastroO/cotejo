using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Abstractions.Telemetry;

namespace Cotejo.Application.Tenancy.IntegrationEvents;

/// <summary>
/// Intent: a platform caller asked to onboard a tenant (ADR-0014 section 8). Registered as
/// <c>tenancy.tenant-onboarding-requested.v1</c> and written in transaction 1, with the pending tenant. Carries no CNPJ,
/// legal name, e-mail, names, idempotency key or secret.
/// </summary>
/// <param name="EventId">Unique id of this event (UUID v7).</param>
/// <param name="OccurredAt">When the request was recorded (UTC).</param>
/// <param name="TenantId">The tenant id Cotejo generated; for a rejection in step 1 it never becomes a tenant.</param>
/// <param name="OperationId">The onboarding request id; links this event to its completed event.</param>
/// <param name="ActorPrincipalType"><c>platform</c>.</param>
/// <param name="ActorSubject">The <c>sub</c> of the caller. Personal data.</param>
/// <param name="ActorClientId">The back-office client that called (<c>azp</c>).</param>
public sealed record TenantOnboardingRequested(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid TenantId,
    Guid OperationId,
    string ActorPrincipalType,
    [property: Personal] string ActorSubject,
    string ActorClientId) : IIntegrationEvent;
