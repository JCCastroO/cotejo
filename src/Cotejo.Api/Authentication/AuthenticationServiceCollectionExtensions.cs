using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Cotejo.Api.Authentication;

internal static class AuthenticationServiceCollectionExtensions
{
    /// <summary>
    /// JWT bearer validation (ADR-0011 sections 2 and 9) and the authorization policies. The default and the
    /// fallback policy require an authenticated user, one valid <c>tenant_id</c> and a consistent
    /// <c>principal_type</c>, so every endpoint is protected and fails closed before any handler runs unless it
    /// opts out with <c>AllowAnonymous()</c>. One policy per role (ADR-0011 section 4) adds the role. The edge step
    /// that writes the claim failures and fills the tenant context is <see cref="CotejoAuthorizationMiddlewareResultHandler"/>.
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

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAuthorizationHandler, TenantRequirementHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAuthorizationHandler, PrincipalTypeRequirementHandler>());
        services.Replace(ServiceDescriptor.Singleton<IAuthorizationMiddlewareResultHandler, CotejoAuthorizationMiddlewareResultHandler>());

        var basePolicy = BasePolicy().Build();
        services.AddAuthorizationBuilder()
            .SetDefaultPolicy(basePolicy)
            .SetFallbackPolicy(basePolicy)
            .AddPolicy(CotejoPolicies.Viewer, RolePolicy(CotejoPolicies.Viewer))
            .AddPolicy(CotejoPolicies.Analyst, RolePolicy(CotejoPolicies.Analyst))
            .AddPolicy(CotejoPolicies.TenantAdmin, RolePolicy(CotejoPolicies.TenantAdmin))
            .AddPolicy(CotejoPolicies.Integration, RolePolicy(CotejoPolicies.Integration))
            .AddPolicy(
                CotejoPolicies.ApiCredentialsAdmin,
                BasePolicy()
                    .RequireRole(CotejoPolicies.TenantAdmin)
                    .RequireClaim(CotejoClaims.PrincipalType, CotejoClaims.UserPrincipal)
                    .Build());

        return services;
    }

    private static AuthorizationPolicyBuilder BasePolicy() =>
        new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .AddRequirements(new TenantRequirement(), new PrincipalTypeRequirement());

    private static AuthorizationPolicy RolePolicy(string role) => BasePolicy().RequireRole(role).Build();
}
