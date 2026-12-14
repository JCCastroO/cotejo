using Cotejo.Domain.Results;

namespace Cotejo.Application.Tenancy.Platform;

/// <summary>Errors of the platform tenant lifecycle operations (ADR-0014 sections 5, 7 and 10). Messages never echo data.</summary>
public static class TenantErrors
{
    /// <summary>The tenant id is malformed or empty.</summary>
    public const string IdInvalidCode = "tenants.id_invalid";

    /// <summary>The tenant does not exist.</summary>
    public const string NotFoundCode = "tenants.not_found";

    /// <summary>The page or page size is out of range.</summary>
    public const string PageInvalidCode = "tenants.page_invalid";

    /// <summary>Abandoning applies only to a Pending tenant.</summary>
    public const string NotPendingCode = "tenants.not_pending";

    /// <summary>The onboarding is still being processed by another call.</summary>
    public const string OnboardingInProgressCode = "tenants.onboarding_in_progress";

    /// <summary>The audit event of the operation could not be written; the operation was not attempted.</summary>
    public const string AuditUnavailableCode = "tenants.audit_unavailable";

    /// <summary>The database could not record the operation.</summary>
    public const string PersistenceFailedCode = "tenants.persistence_failed";

    /// <summary>The admin has no invite to resend: no user exists, the onboarding was rejected or the tenant is suspended.</summary>
    public const string InviteNotAvailableCode = "tenants.invite_not_available";

    /// <summary>The admin already verified the e-mail, so the invite was used.</summary>
    public const string AdminAlreadyVerifiedCode = "tenants.admin_already_verified";

    /// <summary>The largest page size.</summary>
    public const int MaxPageSize = 200;

    /// <summary>The page size when none is given.</summary>
    public const int DefaultPageSize = 50;

    /// <summary>400 for a malformed tenant id.</summary>
    public static Error IdInvalid { get; } = Error.Validation(IdInvalidCode, "The tenant id is not valid.");

    /// <summary>404 for an unknown tenant. Never echoes the id.</summary>
    public static Error NotFound { get; } = Error.NotFound(NotFoundCode, "The tenant was not found.");

    /// <summary>409 for abandoning a tenant that is not Pending.</summary>
    public static Error NotPending { get; } = Error.Conflict(NotPendingCode, "Only a pending onboarding can be abandoned.");

    /// <summary>409 for an onboarding another call is processing.</summary>
    public static Error OnboardingInProgress { get; } =
        Error.Conflict(OnboardingInProgressCode, "The onboarding is still being processed. Retry later.");

    /// <summary>409 for an admin with no invite to resend.</summary>
    public static Error InviteNotAvailable { get; } =
        Error.Conflict(InviteNotAvailableCode, "There is no pending admin invite to resend for this tenant.");

    /// <summary>409 for an admin who already used the invite.</summary>
    public static Error AdminAlreadyVerified { get; } =
        Error.Conflict(AdminAlreadyVerifiedCode, "The tenant admin already verified the e-mail; there is no invite to resend.");
}
