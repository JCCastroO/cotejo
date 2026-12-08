using Cotejo.Application.Tenancy;
using Cotejo.Application.Tenancy.Onboarding;
using Cotejo.Identity.Tenancy;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Cotejo.Identity;

/// <summary>
/// Registers the Identity layer services. The Api composes it via <c>builder.AddIdentity()</c>.
/// </summary>
public static class DependencyInjection
{
    /// <summary>Seconds of the per-attempt timeout (ADR-0013 section 4).</summary>
    internal const int AttemptTimeoutSeconds = 10;

    /// <summary>Seconds of the total timeout across attempts (ADR-0013 section 4).</summary>
    internal const int TotalTimeoutSeconds = 30;

    /// <summary>
    /// Registers the typed Admin API clients behind <see cref="ITenantClientManager"/> (provisioner client) and
    /// <see cref="ITenantAdminProvisioner"/> (onboarding client, ADR-0014), each with its own
    /// token handler (client credentials, token cached and refreshed). Settings bind from <c>Identity</c>
    /// and are validated on first use, so the Api starts without them.
    /// <para>
    /// Resilience: the host's <c>ConfigureHttpClientDefaults</c> (ServiceDefaults) adds the standard handler to
    /// every client. For this project's clients it is replaced by a named standard handler: retries are disabled
    /// for POST, PUT and DELETE (so they are never re-sent), attempt timeout 10 s, total timeout 30 s.
    /// </para>
    /// <para>
    /// Logging: no body or header capture is added. The <c>System.Net.Http.HttpClient.*</c> categories of these
    /// clients are limited to Information in Development (no Trace, which logs headers) and to Warning elsewhere.
    /// </para>
    /// </summary>
    public static IHostApplicationBuilder AddIdentity(this IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.AddIdentity(builder.Configuration);

        builder.Logging.RestrictHttpClientLogging(builder.Environment.IsDevelopment());

        return builder;
    }

    internal static IServiceCollection AddIdentity(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<IdentityOptions>().Bind(configuration.GetSection(IdentityOptions.SectionName));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<IdentityOptions>, IdentityOptionsValidator>());
        services.TryAddSingleton(TimeProvider.System);

        services.AddOptions<OnboardingOptions>().Bind(configuration.GetSection(OnboardingOptions.SectionName));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<OnboardingOptions>, OnboardingOptionsValidator>());

        // One cached token per Admin API client: the provisioner and the onboarding client never share a token.
        services.AddKeyedSingleton<AdminTokenProvider>(AdminClientKind.Provisioner, (provider, key) => CreateTokens(provider, AdminClientKind.Provisioner));
        services.AddKeyedSingleton<AdminTokenProvider>(AdminClientKind.Onboarding, (provider, key) => CreateTokens(provider, AdminClientKind.Onboarding));

        ConfigureResilience(services.AddHttpClient(IdentityHttpClients.Token, ConfigureBaseAddress));

        // The resilience handler is added first, so it is outside the token handler: a retried GET gets a fresh token.
        ConfigureResilience(services.AddHttpClient<ITenantClientManager, KeycloakTenantClientManager>(
                IdentityHttpClients.AdminApi, ConfigureBaseAddress))
            .AddHttpMessageHandler(provider => new AdminTokenHandler(
                provider.GetRequiredKeyedService<AdminTokenProvider>(AdminClientKind.Provisioner)));

        ConfigureResilience(services.AddHttpClient<ITenantAdminProvisioner, KeycloakTenantAdminProvisioner>(
                IdentityHttpClients.OnboardingAdminApi, ConfigureBaseAddress))
            .AddHttpMessageHandler(provider => new AdminTokenHandler(
                provider.GetRequiredKeyedService<AdminTokenProvider>(AdminClientKind.Onboarding)));

        return services;
    }

    private static AdminTokenProvider CreateTokens(IServiceProvider provider, AdminClientKind kind) => new(
        kind,
        provider.GetRequiredService<IHttpClientFactory>(),
        provider.GetRequiredService<IOptions<IdentityOptions>>(),
        provider.GetRequiredService<TimeProvider>(),
        provider.GetRequiredService<ILogger<AdminTokenProvider>>());

    /// <summary>
    /// The framework logs of these clients carry URLs (with Keycloak client UUIDs), and at Trace level the request
    /// headers, including the bearer token, in the structured state. So Trace and Debug are never emitted for them
    /// (Information in Development, Warning elsewhere; ADR-0013 section 4).
    /// </summary>
    internal static ILoggingBuilder RestrictHttpClientLogging(this ILoggingBuilder logging, bool isDevelopment) =>
        logging.AddFilter(
            $"System.Net.Http.HttpClient.{IdentityHttpClients.AdminApi}",
            isDevelopment ? LogLevel.Information : LogLevel.Warning);

    private static void ConfigureBaseAddress(IServiceProvider provider, HttpClient client) =>
        client.BaseAddress = provider.GetRequiredService<IOptions<IdentityOptions>>().Value.BaseAddress;

    // ConfigureHttpClientDefaults (ServiceDefaults) adds one standard handler to every client, and its options are
    // shared by all of them (the defaults builder has no client name), so they cannot be tuned per client. The
    // default handler is therefore removed from these clients and replaced by a named one with the ADR-0013 rules.
    private static IHttpClientBuilder ConfigureResilience(IHttpClientBuilder client)
    {
        client.ConfigureAdditionalHttpMessageHandlers((handlers, _) =>
        {
            for (var index = handlers.Count - 1; index >= 0; index--)
            {
                if (handlers[index] is ResilienceHandler)
                {
                    handlers.RemoveAt(index);
                }
            }
        });

        client.AddStandardResilienceHandler().Configure(options =>
        {
            options.Retry.DisableForUnsafeHttpMethods();
            options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(AttemptTimeoutSeconds);
            options.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(TotalTimeoutSeconds);
        });

        return client;
    }
}
