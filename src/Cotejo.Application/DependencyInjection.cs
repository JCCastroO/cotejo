using FluentValidation;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Application;

/// <summary>
/// Registers the Application layer services. The Api composes it via <c>builder.Services.AddApplication()</c>.
/// </summary>
public static class DependencyInjection
{
    /// <summary>
    /// Registers the mediator (ADR-0001) with a scoped lifetime, so handlers can depend on scoped
    /// services such as a DbContext. The source generator scans only this assembly for requests,
    /// handlers and notifications at compile time and generates the registrations.
    /// Also registers every FluentValidation validator declared in this assembly (ADR-0005),
    /// with the library's default scoped lifetime.
    /// </summary>
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddMediator(options =>
        {
            options.ServiceLifetime = ServiceLifetime.Scoped;
            options.Assemblies = [typeof(DependencyInjection)];
        });

        services.AddValidatorsFromAssembly(typeof(DependencyInjection).Assembly);

        return services;
    }
}
