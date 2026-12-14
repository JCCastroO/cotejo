using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Abstractions.Telemetry;

namespace Cotejo.Application.Tenancy.IntegrationEvents;

/// <summary>
/// Outcome of a tenant lifecycle action (ADR-0014 section 8). Registered as <c>tenancy.tenant-operation-completed.v1</c>.
/// <see cref="Outcome"/> is <c>succeeded</c>, <c>rejected</c> (the action does not apply: wrong status, already verified)
/// or <c>failed</c> (the identity provider or the database failed). Carries no CNPJ, legal name, e-mail, names or secret.
/// </summary>
/// <param name="EventId">Unique id of this event (UUID v7).</param>
/// <param name="OccurredAt">When the action ended (UTC).</param>
/// <param name="TenantId">The tenant the action targets.</param>
/// <param name="OperationId">The id of the matching requested event.</param>
/// <param name="Action"><c>suspend</c>, <c>reactivate</c>, <c>abandon-onboarding</c> or <c>resend-invite</c>.</param>
/// <param name="ActorPrincipalType"><c>platform</c>.</param>
/// <param name="ActorSubject">The <c>sub</c> of the caller. Personal data.</param>
/// <param name="ActorClientId">The back-office client that called (<c>azp</c>).</param>
/// <param name="Outcome"><c>succeeded</c>, <c>rejected</c> or <c>failed</c>.</param>
/// <param name="ErrorCode">The Cotejo error code of a rejected or failed outcome; <see langword="null"/> on success.</param>
public sealed record TenantOperationCompleted(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid TenantId,
    Guid OperationId,
    string Action,
    string ActorPrincipalType,
    [property: Personal] string ActorSubject,
    string ActorClientId,
    string Outcome,
    string? ErrorCode) : IIntegrationEvent;
