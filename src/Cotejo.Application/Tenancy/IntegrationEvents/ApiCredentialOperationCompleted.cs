using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Abstractions.Telemetry;

namespace Cotejo.Application.Tenancy.IntegrationEvents;

/// <summary>
/// Outcome: a credential lifecycle operation finished at the identity provider (ADR-0013 section 7). Registered as
/// <c>tenancy.api-credential-operation-completed.v1</c>. Carries no secret, token or label; the trace id is the outbox
/// row's <c>traceparent</c>.
/// </summary>
/// <param name="EventId">Unique id of this event (UUID v7).</param>
/// <param name="OccurredAt">When the operation completed (UTC).</param>
/// <param name="TenantId">The tenant that owns the credential.</param>
/// <param name="OperationId">The id of the matching requested event.</param>
/// <param name="Action"><c>create</c>, <c>rotate</c> or <c>revoke</c>.</param>
/// <param name="ClientId">The credential's client id.</param>
/// <param name="ActorSubject">The <c>sub</c> of the caller. Personal data.</param>
/// <param name="ActorPrincipalType"><c>user</c>, <c>service</c> or <c>platform</c>.</param>
/// <param name="Outcome"><c>succeeded</c> or <c>failed</c>.</param>
/// <param name="ErrorCode">The Cotejo error code of a failed outcome; <see langword="null"/> on success.</param>
public sealed record ApiCredentialOperationCompleted(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid TenantId,
    Guid OperationId,
    string Action,
    string ClientId,
    [property: Personal] string ActorSubject,
    string ActorPrincipalType,
    string Outcome,
    string? ErrorCode) : IIntegrationEvent;
