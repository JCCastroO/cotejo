using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Abstractions.Telemetry;

namespace Cotejo.Application.Tenancy.IntegrationEvents;

/// <summary>
/// Intent: a credential lifecycle operation is about to call the identity provider (ADR-0013 section 7). Registered as
/// <c>tenancy.api-credential-operation-requested.v1</c>. Carries no secret, token or label; the trace id is the outbox
/// row's <c>traceparent</c>.
/// </summary>
/// <param name="EventId">Unique id of this event (UUID v7).</param>
/// <param name="OccurredAt">When the operation was requested (UTC).</param>
/// <param name="TenantId">The tenant that owns the credential.</param>
/// <param name="OperationId">Links this event to its completed event (UUID v7).</param>
/// <param name="Action"><c>create</c>, <c>rotate</c> or <c>revoke</c>.</param>
/// <param name="ClientId">The credential's client id.</param>
/// <param name="ActorSubject">The <c>sub</c> of the caller. Personal data.</param>
/// <param name="ActorPrincipalType"><c>user</c>, <c>service</c> or <c>platform</c>.</param>
public sealed record ApiCredentialOperationRequested(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid TenantId,
    Guid OperationId,
    string Action,
    string ClientId,
    [property: Personal] string ActorSubject,
    string ActorPrincipalType) : IIntegrationEvent;
