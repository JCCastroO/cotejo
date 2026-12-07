using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Abstractions.Telemetry;

namespace Cotejo.Application.Tenancy.IntegrationEvents;

/// <summary>
/// The outcome of an API credential operation, committed after the identity provider answered (ADR-0013 section 7).
/// A <see cref="ApiCredentialOperationRequested"/> with no matching completion means the outcome is unknown.
/// Never carries the secret, a token or the label.
/// </summary>
/// <param name="EventId">Unique id of this event (UUID v7).</param>
/// <param name="OccurredAt">When the outcome was known (UTC).</param>
/// <param name="TenantId">The tenant that owns the credential.</param>
/// <param name="OperationId">The id of the matching requested event.</param>
/// <param name="Action">One of <see cref="ApiCredentialActions"/>.</param>
/// <param name="ClientId">The credential's client id.</param>
/// <param name="ActorSubject">The <c>sub</c> of the user who asked. Personal data.</param>
/// <param name="ActorPrincipalType">The actor's <c>principal_type</c>.</param>
/// <param name="Outcome">One of <see cref="ApiCredentialOutcomes"/>.</param>
/// <param name="ErrorCode">The <c>Error.Code</c> of a failed outcome; <see langword="null"/> on success.</param>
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

/// <summary>The <c>Action</c> values of the credential operation events.</summary>
public static class ApiCredentialActions
{
    /// <summary>A credential was created.</summary>
    public const string Create = "create";
}

/// <summary>The <c>Outcome</c> values of <see cref="ApiCredentialOperationCompleted"/>.</summary>
public static class ApiCredentialOutcomes
{
    /// <summary>The identity provider carried out the operation.</summary>
    public const string Succeeded = "succeeded";

    /// <summary>The operation failed.</summary>
    public const string Failed = "failed";
}
