using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Abstractions.Telemetry;

namespace Cotejo.Application.Tenancy.IntegrationEvents;

/// <summary>
/// Intent: a platform caller asked for a tenant lifecycle action (ADR-0014 section 8): suspend, reactivate, abandon
/// onboarding or resend invite. Registered as <c>tenancy.tenant-operation-requested.v1</c>. Carries no CNPJ, legal name,
/// e-mail, names or secret.
/// </summary>
/// <param name="EventId">Unique id of this event (UUID v7).</param>
/// <param name="OccurredAt">When the action was requested (UTC).</param>
/// <param name="TenantId">The tenant the action targets.</param>
/// <param name="OperationId">Links this event to its completed event (UUID v7).</param>
/// <param name="Action"><c>suspend</c>, <c>reactivate</c>, <c>abandon-onboarding</c> or <c>resend-invite</c>.</param>
/// <param name="ActorPrincipalType"><c>platform</c>.</param>
/// <param name="ActorSubject">The <c>sub</c> of the caller. Personal data.</param>
/// <param name="ActorClientId">The back-office client that called (<c>azp</c>).</param>
public sealed record TenantOperationRequested(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid TenantId,
    Guid OperationId,
    string Action,
    string ActorPrincipalType,
    [property: Personal] string ActorSubject,
    string ActorClientId) : IIntegrationEvent;
