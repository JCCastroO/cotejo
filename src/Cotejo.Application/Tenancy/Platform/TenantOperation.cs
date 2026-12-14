namespace Cotejo.Application.Tenancy.Platform;

/// <summary>The action values of the tenant lifecycle audit events (ADR-0014 section 8).</summary>
public static class TenantActions
{
    /// <summary>Active to Suspended.</summary>
    public const string Suspend = "suspend";

    /// <summary>Suspended to Active.</summary>
    public const string Reactivate = "reactivate";

    /// <summary>Delete the admin user of a pending onboarding and reject the request.</summary>
    public const string AbandonOnboarding = "abandon-onboarding";

    /// <summary>Send the admin a new invite link.</summary>
    public const string ResendInvite = "resend-invite";
}

/// <summary>One audited platform action on a tenant; links the requested and completed events.</summary>
/// <param name="OperationId">The id both events carry.</param>
/// <param name="Action">One of <see cref="TenantActions"/>.</param>
/// <param name="TenantId">The target tenant.</param>
public sealed record TenantOperation(Guid OperationId, string Action, Guid TenantId);
