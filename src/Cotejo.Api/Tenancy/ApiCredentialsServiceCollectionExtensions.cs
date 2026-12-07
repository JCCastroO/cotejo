using Cotejo.Application.Tenancy.ApiCredentials;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Cotejo.Api.Tenancy;

internal static class ApiCredentialsServiceCollectionExtensions
{
    /// <summary>
    /// Binds <c>ApiCredentials:MaxPerTenant</c> (default 10, valid range 1-100; ADR-0013 section 5). An invalid value
    /// fails the host at startup.
    /// </summary>
    public static IServiceCollection AddApiCredentialLimit(this IServiceCollection services, IConfiguration configuration)
    {
        var configured = configuration
            .GetSection(ApiCredentialLimit.SectionName)
            .GetValue<int?>(nameof(ApiCredentialLimit.MaxPerTenant));
        var maxPerTenant = configured ?? ApiCredentialLimit.DefaultMaxPerTenant;

        if (!ApiCredentialLimit.IsValid(maxPerTenant))
        {
            throw new InvalidOperationException(
                $"{ApiCredentialLimit.SectionName}:{nameof(ApiCredentialLimit.MaxPerTenant)} must be between "
                + $"{ApiCredentialLimit.MinAllowed} and {ApiCredentialLimit.MaxAllowed}.");
        }

        services.Replace(ServiceDescriptor.Singleton(new ApiCredentialLimit(maxPerTenant)));
        return services;
    }
}
