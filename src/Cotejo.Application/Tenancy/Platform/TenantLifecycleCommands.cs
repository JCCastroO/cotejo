using Cotejo.Domain.Results;
using Mediator;

namespace Cotejo.Application.Tenancy.Platform;

/// <summary>Suspends an Active tenant (ADR-0014 sections 4 and 10). Platform only; its tokens stop within the active-tenant cache TTL.</summary>
/// <param name="TenantId">The tenant to suspend.</param>
public sealed record SuspendTenantCommand(Guid TenantId) : IRequest<Result>;

/// <summary>Reactivates a Suspended tenant (ADR-0014 sections 4 and 10). Platform only. A Pending tenant is a conflict.</summary>
/// <param name="TenantId">The tenant to reactivate.</param>
public sealed record ReactivateTenantCommand(Guid TenantId) : IRequest<Result>;

/// <summary>
/// Abandons a Pending onboarding (ADR-0014 section 5): deletes the Keycloak user that onboarding created, marks the request
/// Rejected and deletes the pending tenant, which frees its CNPJ. Platform only. Deleting an Active tenant is out of scope.
/// </summary>
/// <param name="TenantId">The pending tenant.</param>
public sealed record AbandonOnboardingCommand(Guid TenantId) : IRequest<Result>;

/// <summary>
/// Sends the tenant admin a new invite link (ADR-0014 section 7, 72 hours by default) when the onboarding is Pending or the
/// admin has not verified the e-mail yet. Platform only.
/// </summary>
/// <param name="TenantId">The tenant whose admin is invited again.</param>
public sealed record ResendAdminInviteCommand(Guid TenantId) : IRequest<Result>;
