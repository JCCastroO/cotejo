using Cotejo.Application.Tenancy.Onboarding;
using Cotejo.Domain.Results;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Api.IntegrationTests.Infrastructure;

/// <summary>
/// The in-memory identity provider behind <see cref="ITenantAdminProvisioner"/> for the onboarding endpoint tests. It
/// counts every call and can be told to fail a step. Shared by every scope of one test host.
/// </summary>
public sealed class FakeTenantAdminProvisioner : ITenantAdminProvisioner
{
    private int _creates;
    private int _assigns;
    private int _invites;
    private int _deletes;

    /// <summary>When set, <c>CreateOrAdoptAsync</c> returns this failure.</summary>
    public Error? CreateFailure { get; set; }

    /// <summary>When set, <c>SendInviteAsync</c> returns this failure.</summary>
    public Error? InviteFailure { get; set; }

    public int Creates => Volatile.Read(ref _creates);

    public int Assigns => Volatile.Read(ref _assigns);

    public int Invites => Volatile.Read(ref _invites);

    public int Deletes => Volatile.Read(ref _deletes);

    /// <summary>What <c>GetAsync</c> reports: whether the admin used the invite link.</summary>
    public bool EmailVerified { get; set; }

    /// <summary>When set, <c>DeleteAsync</c> returns this failure.</summary>
    public Error? DeleteFailure { get; set; }

    public int Calls => Creates + Assigns + Invites;

    public static void Install(IServiceCollection services, FakeTenantAdminProvisioner provisioner) =>
        services.AddSingleton<ITenantAdminProvisioner>(provisioner);

    public Task<Result<TenantAdminUser>> CreateOrAdoptAsync(TenantAdminRequest request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _creates);
        return Task.FromResult(CreateFailure is { } failure
            ? Result<TenantAdminUser>.Failure(failure)
            : Result<TenantAdminUser>.Success(new TenantAdminUser(request.OnboardingId.ToString("N"), request.TenantId, request.OnboardingId)));
    }

    public Task<Result> AssignTenantAdminRoleAsync(string userId, Guid onboardingId, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _assigns);
        return Task.FromResult(Result.Success());
    }

    public Task<Result> SendInviteAsync(string userId, Guid onboardingId, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _invites);
        return Task.FromResult(InviteFailure is { } failure ? Result.Failure(failure) : Result.Success());
    }

    public Task<Result<TenantAdminUser>> GetAsync(string userId, CancellationToken cancellationToken) =>
        Task.FromResult(Result<TenantAdminUser>.Success(
            new TenantAdminUser(userId, null, Guid.TryParse(userId, out var onboarding) ? onboarding : null, EmailVerified)));

    public Task<Result> DeleteAsync(string userId, Guid onboardingId, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _deletes);
        return Task.FromResult(DeleteFailure is { } failure ? Result.Failure(failure) : Result.Success());
    }
}
