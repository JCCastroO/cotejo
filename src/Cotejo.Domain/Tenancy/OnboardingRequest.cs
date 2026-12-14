using Cotejo.Domain.Abstractions;
using Cotejo.Domain.Results;

namespace Cotejo.Domain.Tenancy;

/// <summary>
/// The idempotency record of one onboarding call, stored in <c>tenancy.onboarding_requests</c> (ADR-0014 section 5).
/// It is platform-level like <see cref="Tenant"/>, so it is not <see cref="ITenantOwned"/>: <see cref="TenantId"/> is the
/// tenant the call creates, not an owner. It holds the request hash and progress markers only; never the CNPJ, the
/// legal name or the admin's e-mail or names.
/// </summary>
public sealed class OnboardingRequest : AggregateRoot
{
    /// <summary>Error code of an invalid idempotency key.</summary>
    public const string KeyInvalidCode = "onboarding.idempotency_key_invalid";

    /// <summary>Error code of an invalid caller client id.</summary>
    public const string CallerInvalidCode = "onboarding.caller_invalid";

    /// <summary>Error code of a status change that is not allowed.</summary>
    public const string InvalidTransitionCode = "onboarding.request_invalid_transition";

    /// <summary>Maximum length of the idempotency key.</summary>
    public const int KeyMaxLength = 64;

    /// <summary>Maximum length of the caller client id.</summary>
    public const int CallerClientIdMaxLength = 255;

    /// <summary>Maximum length of the stored error code.</summary>
    public const int ErrorCodeMaxLength = 100;

    /// <summary>Maximum length of the Keycloak user id.</summary>
    public const int KeycloakUserIdMaxLength = 64;

    private OnboardingRequest(
        Guid id,
        string callerClientId,
        string idempotencyKey,
        OnboardingRequestHash requestHash,
        Guid tenantId,
        DateTimeOffset createdAt,
        DateTimeOffset? leaseUntil)
        : base(id)
    {
        CallerClientId = callerClientId;
        IdempotencyKey = idempotencyKey;
        RequestHash = requestHash;
        TenantId = tenantId;
        Status = OnboardingRequestStatus.Pending;
        CreatedAt = createdAt;
        LeaseUntil = leaseUntil;
    }

    /// <summary>The OAuth client of the back-office system that called (<c>azp</c>). Part of the unique key.</summary>
    public string CallerClientId { get; private set; }

    /// <summary>The caller's <c>Idempotency-Key</c>, 1 to 64 printable ASCII characters. Part of the unique key.</summary>
    public string IdempotencyKey { get; private set; }

    /// <summary>SHA-256 of the canonical request.</summary>
    public OnboardingRequestHash RequestHash { get; private set; }

    /// <summary>
    /// The id generated for the tenant this call creates. After a <see cref="OnboardingRequestStatus.Rejected"/> in
    /// step 1 it never became a <see cref="Tenant"/>.
    /// </summary>
    public Guid TenantId { get; private set; }

    /// <summary>The current status.</summary>
    public OnboardingRequestStatus Status { get; private set; }

    /// <summary>The Keycloak id of the admin user, once step 2 stored it.</summary>
    public string? KeycloakUserId { get; private set; }

    /// <summary>When the invite e-mail was sent; set once, so a resume never sends it twice.</summary>
    public DateTimeOffset? InviteSentAt { get; private set; }

    /// <summary>
    /// While <see cref="OnboardingRequestStatus.Pending"/>, the instant until which the current attempt owns the
    /// request; <see langword="null"/> once it is finished. The lease is taken with a conditional update in the store.
    /// </summary>
    public DateTimeOffset? LeaseUntil { get; private set; }

    /// <summary>When the row was created.</summary>
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>When the request became Completed or Rejected.</summary>
    public DateTimeOffset? CompletedAt { get; private set; }

    /// <summary>The error code of a Rejected request (for example <c>onboarding.cnpj_taken</c>).</summary>
    public string? LastErrorCode { get; private set; }

    /// <summary>
    /// Starts a <see cref="OnboardingRequestStatus.Pending"/> request holding the lease until
    /// <paramref name="createdAt"/> plus <paramref name="leaseDuration"/>. Returns a
    /// <see cref="ErrorKind.Validation"/> error when the key is not 1-64 printable ASCII characters or the caller
    /// client id is empty or too long.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="id"/> or <paramref name="tenantId"/> is <see cref="Guid.Empty"/>, or the lease is not positive.</exception>
    public static Result<OnboardingRequest> Start(
        Guid id,
        string? callerClientId,
        string? idempotencyKey,
        OnboardingRequestHash requestHash,
        Guid tenantId,
        DateTimeOffset createdAt,
        TimeSpan leaseDuration)
    {
        ArgumentNullException.ThrowIfNull(requestHash);
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("A tenant id cannot be empty.", nameof(tenantId));
        }

        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(leaseDuration, TimeSpan.Zero);

        if (string.IsNullOrWhiteSpace(callerClientId) || callerClientId.Length > CallerClientIdMaxLength)
        {
            return Error.Validation(CallerInvalidCode, "The caller client id is required.");
        }

        if (!IsValidKey(idempotencyKey))
        {
            return Error.Validation(
                KeyInvalidCode,
                $"The Idempotency-Key must have 1 to {KeyMaxLength} printable ASCII characters.");
        }

        return new OnboardingRequest(id, callerClientId, idempotencyKey!, requestHash, tenantId, createdAt, createdAt + leaseDuration);
    }

    /// <summary>Records the Keycloak user id (step 2). Only while Pending.</summary>
    public Result RecordKeycloakUser(string keycloakUserId)
    {
        if (string.IsNullOrWhiteSpace(keycloakUserId) || keycloakUserId.Length > KeycloakUserIdMaxLength)
        {
            throw new ArgumentException("The Keycloak user id is required.", nameof(keycloakUserId));
        }

        if (Status != OnboardingRequestStatus.Pending)
        {
            return InvalidTransition("record the Keycloak user of");
        }

        KeycloakUserId = keycloakUserId;
        return Result.Success();
    }

    /// <summary>Records that the invite was sent (step 4). Keeps the first instant when called again. Only while Pending.</summary>
    public Result MarkInviteSent(DateTimeOffset now)
    {
        if (Status != OnboardingRequestStatus.Pending)
        {
            return InvalidTransition("mark the invite of");
        }

        InviteSentAt ??= now;
        return Result.Success();
    }

    /// <summary>Pending to Completed (step 5). Releases the lease.</summary>
    public Result Complete(DateTimeOffset now)
    {
        if (Status != OnboardingRequestStatus.Pending)
        {
            return InvalidTransition("complete");
        }

        Status = OnboardingRequestStatus.Completed;
        CompletedAt = now;
        LeaseUntil = null;
        return Result.Success();
    }

    /// <summary>Pending to Rejected, with the error code to replay. Releases the lease.</summary>
    public Result Reject(string errorCode, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(errorCode) || errorCode.Length > ErrorCodeMaxLength)
        {
            throw new ArgumentException("The error code is required.", nameof(errorCode));
        }

        if (Status != OnboardingRequestStatus.Pending)
        {
            return InvalidTransition("reject");
        }

        Status = OnboardingRequestStatus.Rejected;
        LastErrorCode = errorCode;
        CompletedAt = now;
        LeaseUntil = null;
        return Result.Success();
    }

    /// <summary>Whether <paramref name="key"/> is 1 to 64 printable ASCII characters.</summary>
    public static bool IsValidKey(string? key) =>
        key is { Length: >= 1 and <= KeyMaxLength } && key.All(c => c is >= ' ' and <= '~');

    private Result InvalidTransition(string action) =>
        Error.Conflict(InvalidTransitionCode, $"A {Status} onboarding request cannot {action}.");
}
