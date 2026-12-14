using Cotejo.Application.Tenancy.Onboarding;
using Cotejo.Domain.Results;

namespace Cotejo.Application.Tenancy.Platform;

/// <summary>Error codes and errors of the onboarding command (ADR-0014 section 5). Messages never echo request data.</summary>
public static class OnboardingErrors
{
    /// <summary>The CNPJ already belongs to a tenant. Never says which one.</summary>
    public const string CnpjTakenCode = "onboarding.cnpj_taken";

    /// <summary>Another identity-provider user already holds the admin e-mail.</summary>
    public const string AdminEmailTakenCode = ITenantAdminProvisioner.AdminEmailTakenCode;

    /// <summary>The admin e-mail is not valid.</summary>
    public const string AdminEmailInvalidCode = "onboarding.admin_email_invalid";

    /// <summary>The admin first or last name is not valid.</summary>
    public const string AdminNameInvalidCode = "onboarding.admin_name_invalid";

    /// <summary>The onboarding was abandoned by the platform (ADR-0014 section 5); stored on the Rejected request.</summary>
    public const string AbandonedCode = "onboarding.abandoned";

    /// <summary>A step failed in a way the caller cannot fix; the request stays Pending.</summary>
    public const string IdentityFailedCode = "onboarding.identity_failed";

    /// <summary>The database could not record a step; the request stays Pending, or nothing was written.</summary>
    public const string PersistenceFailedCode = "onboarding.persistence_failed";

    /// <summary>The pending tenant of a Pending request is missing.</summary>
    public const string TenantMissingCode = "onboarding.tenant_missing";

    /// <summary>409 for a CNPJ that belongs to a tenant.</summary>
    public static Error CnpjTaken { get; } = Error.Conflict(CnpjTakenCode, "The CNPJ is already registered.");

    /// <summary>409 for an admin e-mail that another user holds.</summary>
    public static Error AdminEmailTaken { get; } = Error.Conflict(AdminEmailTakenCode, "The admin e-mail is already in use.");

    /// <summary>The error stored with a Rejected request, rebuilt for a replay.</summary>
    public static Error FromRejectionCode(string? code) => code switch
    {
        CnpjTakenCode => CnpjTaken,
        AdminEmailTakenCode => AdminEmailTaken,
        AbandonedCode => Error.Conflict(AbandonedCode, "The onboarding was abandoned."),
        _ => Error.Conflict(code ?? "onboarding.rejected", "The onboarding request was rejected."),
    };
}
