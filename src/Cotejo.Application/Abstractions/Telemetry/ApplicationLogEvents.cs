namespace Cotejo.Application.Abstractions.Telemetry;

/// <summary>
/// Event ids of <c>Cotejo.Application</c> log messages (ADR-0010 section 3, range 2000-2999;
/// 2000-2099 are the shared kernel behaviours). Kept in one place so duplicates are visible in review.
/// </summary>
public static class ApplicationLogEvents
{
    /// <summary>A mediator request started.</summary>
    public const int RequestStarted = 2000;

    /// <summary>A mediator request completed with a success.</summary>
    public const int RequestSucceeded = 2001;

    /// <summary>A mediator request completed with a failed <c>Result</c>.</summary>
    public const int RequestFailed = 2002;

    /// <summary>A mediator request completed with an exception.</summary>
    public const int RequestThrew = 2003;

    /// <summary>A mediator request was cancelled by its caller (cancelled token, <c>OperationCanceledException</c>).</summary>
    public const int RequestCancelled = 2004;

    /// <summary>The requested audit event of a credential operation could not be written; the operation was not attempted (Tenancy, 2100-2199).</summary>
    public const int ApiCredentialRequestedEventFailed = 2100;

    /// <summary>The completed audit event of a credential operation could not be written after the identity provider was called.</summary>
    public const int ApiCredentialCompletedEventFailed = 2101;

    /// <summary>An onboarding step failed or could not be persisted; the request stays Pending and resumes on retry.</summary>
    public const int OnboardingStepFailed = 2102;

    /// <summary>The tenant registry could not be read while checking that a token's tenant is active; the request fails closed (503).</summary>
    public const int TenantLookupFailed = 2103;

    /// <summary>The requested audit event of a tenant lifecycle action could not be written; the action was not attempted.</summary>
    public const int TenantOperationRequestedEventFailed = 2104;

    /// <summary>The completed audit event of a tenant lifecycle action could not be written after the action happened.</summary>
    public const int TenantOperationCompletedEventFailed = 2105;

    /// <summary>A platform tenant lifecycle step failed to persist or call the identity provider.</summary>
    public const int TenantOperationFailed = 2106;
}
