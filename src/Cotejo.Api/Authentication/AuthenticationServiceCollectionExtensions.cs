using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Cotejo.Api.Authentication;

internal static class AuthenticationServiceCollectionExtensions
{
    /// <summary>
    /// JWT bearer validation (ADR-0011 sections 2 and 9) and the authorization policies (ADR-0014 section 1). The
    /// default and the fallback policy are <see cref="CotejoPolicies.TenantPrincipal"/>: an authenticated
    /// <c>user</c> or <c>service</c> principal with one valid <c>tenant_id</c>, so every endpoint is protected and
    /// fails closed before any handler runs unless it opts out with <c>AllowAnonymous()</c>. One policy per role
    /// (ADR-0011 section 4) adds the role to it. <see cref="CotejoPolicies.PlatformAdmin"/> is the policy of the
    /// <c>/api/v1/platform</c> route group only. The edge step that writes the claim failures and fills the tenant
    /// context and the actor is <see cref="CotejoAuthorizationMiddlewareResultHandler"/>.
    /// The settings are validated when the host starts.
    /// </summary>
    public static IServiceCollection AddCotejoAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<AuthenticationSettings>()
            .Bind(configuration.GetSection(AuthenticationSettings.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<AuthenticationSettings>, AuthenticationSettingsValidator>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IConfigureOptions<JwtBearerOptions>, ConfigureJwtBearerOptions>());

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer();

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAuthorizationHandler, TenantPrincipalRequirementHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAuthorizationHandler, PlatformPrincipalRequirementHandler>());
        services.Replace(ServiceDescriptor.Singleton<IAuthorizationMiddlewareResultHandler, CotejoAuthorizationMiddlewareResultHandler>());

        var tenantPrincipal = TenantPrincipalPolicy().Build();
        services.AddAuthorizationBuilder()
            .SetDefaultPolicy(tenantPrincipal)
            .SetFallbackPolicy(tenantPrincipal)
            .AddPolicy(CotejoPolicies.TenantPrincipal, tenantPrincipal)
            .AddPolicy(CotejoPolicies.Viewer, RolePolicy(CotejoPolicies.Viewer))
            .AddPolicy(CotejoPolicies.Analyst, RolePolicy(CotejoPolicies.Analyst))
            .AddPolicy(CotejoPolicies.TenantAdmin, RolePolicy(CotejoPolicies.TenantAdmin))
            .AddPolicy(CotejoPolicies.Integration, RolePolicy(CotejoPolicies.Integration))
            .AddPolicy(
                CotejoPolicies.ApiCredentialsAdmin,
                TenantPrincipalPolicy()
                    .RequireRole(CotejoPolicies.TenantAdmin)
                    .RequireClaim(CotejoClaims.PrincipalType, CotejoClaims.UserPrincipal)
                    .Build())
            .AddPolicy(
                CotejoPolicies.PlatformAdmin,
                new AuthorizationPolicyBuilder()
                    .RequireAuthenticatedUser()
                    .AddRequirements(new PlatformPrincipalRequirement())
                    .RequireClaim(CotejoClaims.PrincipalType, CotejoClaims.PlatformPrincipal)
                    .RequireRole(CotejoPolicies.PlatformAdminRole)
                    .Build());

        return services;
    }

    private static AuthorizationPolicyBuilder TenantPrincipalPolicy() =>
        new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .AddRequirements(new TenantPrincipalRequirement());

    private static AuthorizationPolicy RolePolicy(string role) => TenantPrincipalPolicy().RequireRole(role).Build();
}
