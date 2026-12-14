using Cotejo.Application.Abstractions.Telemetry;
using Cotejo.Domain.Audit;

namespace Cotejo.Application.Audit;

/// <summary>
/// One audited operation, built from its <c>requested</c> entry and, when present, its <c>completed</c> entry.
/// </summary>
/// <param name="OperationId">Links the two entries.</param>
/// <param name="TenantId">The tenant the events name.</param>
/// <param name="Category">See <see cref="AuditEntry.Category"/>.</param>
/// <param name="Action">See <see cref="AuditEntry.Action"/>.</param>
/// <param name="ClientId">The credential's client id, if any.</param>
/// <param name="ActorSubject">The actor's <c>sub</c>. Personal.</param>
/// <param name="ActorPrincipalType">The actor's principal type.</param>
/// <param name="ActorClientId">The platform actor's client id, if any.</param>
/// <param name="RequestedAt">When the request was made.</param>
/// <param name="CompletedAt">When the operation completed; <see langword="null"/> when no completion was recorded.</param>
/// <param name="Outcome">The completion's outcome, or <see cref="AuditEntry.UnknownOutcome"/> when there is none.</param>
/// <param name="ErrorCode">The completion's error code, if any.</param>
/// <param name="TraceId">The trace id of the request, if its outbox row had one.</param>
public sealed record AuditOperationView(
    Guid OperationId,
    Guid TenantId,
    string Category,
    string Action,
    string? ClientId,
    [property: Personal] string ActorSubject,
    string ActorPrincipalType,
    string? ActorClientId,
    DateTimeOffset RequestedAt,
    DateTimeOffset? CompletedAt,
    string Outcome,
    string? ErrorCode,
    string? TraceId)
{
    /// <summary>Builds the view of <paramref name="requested"/>, completed by <paramref name="completed"/> when known.</summary>
    public static AuditOperationView From(AuditEntry requested, AuditEntry? completed)
    {
        ArgumentNullException.ThrowIfNull(requested);

        return new AuditOperationView(
            requested.OperationId,
            requested.TenantId,
            requested.Category,
            requested.Action,
            requested.ClientId,
            requested.ActorSubject,
            requested.ActorPrincipalType,
            requested.ActorClientId,
            requested.OccurredAt,
            completed?.OccurredAt,
            completed?.Outcome ?? AuditEntry.UnknownOutcome,
            completed?.ErrorCode,
            requested.TraceId);
    }
}
