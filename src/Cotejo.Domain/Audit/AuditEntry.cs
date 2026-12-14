using Cotejo.Domain.Abstractions;
using Cotejo.Domain.Results;

namespace Cotejo.Domain.Audit;

/// <summary>
/// One immutable row of the audit trail: the record of one <c>requested</c> or <c>completed</c> integration event of a
/// Tenancy operation (ADR-0013 section 7, ADR-0014 section 8). The <see cref="Id"/> is the integration event id, so
/// consuming the same event twice can never write two rows.
/// </summary>
/// <remarks>
/// <para>
/// Append-only by design: there is no member that changes an entry, and the repository has no remove (ADR-0013
/// resolved questions: entries are kept at least one year). An operation is shown by pairing its two entries; one
/// <see cref="Requested"/> entry without a <see cref="Completed"/> one reads as <see cref="UnknownOutcome"/>, never as a
/// guess.
/// </para>
/// <para>
/// Deliberately not <see cref="ITenantOwned"/>: the trail is cross-tenant platform data read only by Cotejo operators,
/// so the tenant query filter must neither hide nor expose it. <see cref="TenantId"/> is plain data, and for a rejected
/// onboarding it is the generated id that never became a tenant. <see cref="ActorSubject"/> is Personal; the Application
/// read model that carries it classifies it (this layer has no packages).
/// </para>
/// </remarks>
public sealed class AuditEntry : AggregateRoot
{
    /// <summary>Error code of an entry that breaks the shape rules.</summary>
    public const string InvalidCode = "audit.entry_invalid";

    /// <summary>The phase of the event that announces an operation.</summary>
    public const string Requested = "requested";

    /// <summary>The phase of the event that reports an operation's outcome.</summary>
    public const string Completed = "completed";

    /// <summary>The category of an API credential operation (ADR-0013).</summary>
    public const string ApiCredentialCategory = "api-credential";

    /// <summary>The category of a tenant onboarding (ADR-0014).</summary>
    public const string TenantOnboardingCategory = "tenant-onboarding";

    /// <summary>The outcome shown for a requested operation that has no completion.</summary>
    public const string UnknownOutcome = "unknown";

    /// <summary>Maximum length of the short code fields (category, phase, action, principal type, outcome).</summary>
    public const int CodeMaxLength = 32;

    /// <summary>Maximum length of the client ids and the actor subject.</summary>
    public const int IdentifierMaxLength = 255;

    /// <summary>Maximum length of the error code.</summary>
    public const int ErrorCodeMaxLength = 100;

    /// <summary>Length of a W3C trace id (32 lowercase hexadecimal characters).</summary>
    public const int TraceIdLength = 32;

    private AuditEntry(
        Guid id,
        Guid tenantId,
        Guid operationId,
        string category,
        string phase,
        string action,
        string? clientId,
        string actorPrincipalType,
        string actorSubject,
        string? actorClientId,
        string? outcome,
        string? errorCode,
        DateTimeOffset occurredAt,
        string? traceId,
        DateTimeOffset recordedAt)
        : base(id)
    {
        TenantId = tenantId;
        OperationId = operationId;
        Category = category;
        Phase = phase;
        Action = action;
        ClientId = clientId;
        ActorPrincipalType = actorPrincipalType;
        ActorSubject = actorSubject;
        ActorClientId = actorClientId;
        Outcome = outcome;
        ErrorCode = errorCode;
        OccurredAt = occurredAt;
        TraceId = traceId;
        RecordedAt = recordedAt;
    }

    /// <summary>The tenant the event names. Plain data, not an owner (see the type remarks).</summary>
    public Guid TenantId { get; private set; }

    /// <summary>Links the <see cref="Requested"/> and <see cref="Completed"/> entries of one operation.</summary>
    public Guid OperationId { get; private set; }

    /// <summary>The kind of operation: <see cref="ApiCredentialCategory"/> or <see cref="TenantOnboardingCategory"/>.</summary>
    public string Category { get; private set; }

    /// <summary><see cref="Requested"/> or <see cref="Completed"/>.</summary>
    public string Phase { get; private set; }

    /// <summary>The action: create, rotate or revoke for a credential; onboard for an onboarding.</summary>
    public string Action { get; private set; }

    /// <summary>The credential's client id; <see langword="null"/> for an onboarding.</summary>
    public string? ClientId { get; private set; }

    /// <summary>The actor's principal type, as the event carried it.</summary>
    public string ActorPrincipalType { get; private set; }

    /// <summary>The actor's <c>sub</c>. Personal.</summary>
    public string ActorSubject { get; private set; }

    /// <summary>The actor's client id (<c>azp</c>) for platform actors; <see langword="null"/> otherwise.</summary>
    public string? ActorClientId { get; private set; }

    /// <summary>The outcome of a <see cref="Completed"/> entry; <see langword="null"/> on a <see cref="Requested"/> one.</summary>
    public string? Outcome { get; private set; }

    /// <summary>The error code of a failed or rejected completion.</summary>
    public string? ErrorCode { get; private set; }

    /// <summary>When the event occurred, UTC.</summary>
    public DateTimeOffset OccurredAt { get; private set; }

    /// <summary>
    /// The W3C trace id of the relay dispatch, which continues the outbox row's <c>traceparent</c> (ADR-0008 section 3);
    /// <see langword="null"/> when no activity was current.
    /// </summary>
    public string? TraceId { get; private set; }

    /// <summary>When Audit recorded the entry, UTC. The retention clock of the one-year minimum.</summary>
    public DateTimeOffset RecordedAt { get; private set; }

    /// <summary>
    /// Creates an entry. Returns a <see cref="ErrorKind.Validation"/> error (<see cref="InvalidCode"/>) when a required
    /// text is missing or too long, the phase is not <see cref="Requested"/> or <see cref="Completed"/>, a completion
    /// has no outcome, a request has one, or the trace id is not 32 hexadecimal characters.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="eventId"/> is <see cref="Guid.Empty"/>.</exception>
    public static Result<AuditEntry> Create(
        Guid eventId,
        Guid tenantId,
        Guid operationId,
        string? category,
        string? phase,
        string? action,
        string? clientId,
        string? actorPrincipalType,
        string? actorSubject,
        string? actorClientId,
        string? outcome,
        string? errorCode,
        DateTimeOffset occurredAt,
        string? traceId,
        DateTimeOffset recordedAt)
    {
        if (eventId == Guid.Empty)
        {
            throw new ArgumentException("An audit entry id cannot be empty.", nameof(eventId));
        }

        string? problem = null;
        if (operationId == Guid.Empty)
        {
            problem = "operation id";
        }
        else if (!IsText(category, CodeMaxLength))
        {
            problem = "category";
        }
        else if (phase is not (Requested or Completed))
        {
            problem = "phase";
        }
        else if (!IsText(action, CodeMaxLength))
        {
            problem = "action";
        }
        else if (!IsText(actorPrincipalType, CodeMaxLength))
        {
            problem = "actor principal type";
        }
        else if (!IsText(actorSubject, IdentifierMaxLength))
        {
            problem = "actor subject";
        }
        else if (clientId is not null && !IsText(clientId, IdentifierMaxLength))
        {
            problem = "client id";
        }
        else if (actorClientId is not null && !IsText(actorClientId, IdentifierMaxLength))
        {
            problem = "actor client id";
        }
        else if (phase == Completed && !IsText(outcome, CodeMaxLength))
        {
            problem = "outcome of a completion";
        }
        else if (phase == Requested && outcome is not null)
        {
            problem = "outcome of a request (must be empty)";
        }
        else if (errorCode is not null && !IsText(errorCode, ErrorCodeMaxLength))
        {
            problem = "error code";
        }
        else if (traceId is not null && !IsTraceId(traceId))
        {
            problem = "trace id";
        }

        if (problem is not null)
        {
            // Names the field only: the values can be personal data.
            return Error.Validation(InvalidCode, $"The audit entry has an invalid {problem}.");
        }

        return new AuditEntry(
            eventId, tenantId, operationId, category!, phase!, action!, clientId, actorPrincipalType!, actorSubject!,
            actorClientId, outcome, errorCode, occurredAt.ToUniversalTime(), traceId, recordedAt.ToUniversalTime());
    }

    private static bool IsText(string? value, int maxLength) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= maxLength;

    private static bool IsTraceId(string value) =>
        value.Length == TraceIdLength && value.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));
}
