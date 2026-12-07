using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Abstractions.Telemetry;

namespace Cotejo.Application.Tenancy.IntegrationEvents;

/// <summary>
/// The intent to run an API credential operation, committed before the identity provider is called
/// (ADR-0013 section 7). Never carries the secret, a token or the label.
/// </summary>
/// <param name="EventId">Unique id of this event (UUID v7).</param>
/// <param name="OccurredAt">When the operation was requested (UTC).</param>
/// <param name="TenantId">The tenant that owns the credential.</param>
/// <param name="OperationId">Links this event to its <see cref="ApiCredentialOperationCompleted"/> (UUID v7).</param>
/// <param name="Action">One of <see cref="ApiCredentialActions"/>.</param>
/// <param name="ClientId">The credential's client id.</param>
/// <param name="ActorSubject">The <c>sub</c> of the user who asked. Personal data.</param>
/// <param name="ActorPrincipalType">The actor's <c>principal_type</c>.</param>
public sealed record ApiCredentialOperationRequested(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid TenantId,
    Guid OperationId,
    string Action,
    string ClientId,
    [property: Personal] string ActorSubject,
    string ActorPrincipalType) : IIntegrationEvent;
