using Cotejo.Application.Tenancy;
using Cotejo.Data;
using Cotejo.Domain.Results;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Api.IntegrationTests.Infrastructure;

/// <summary>
/// The in-memory identity provider behind <see cref="ITenantClientManager"/> for the API credential tests: it keeps
/// credentials per tenant, can be told to fail, and records whether a database transaction was open on the scope
/// while it was called (ADR-0013 section 7). Shared by every scope of one test host.
/// </summary>
public sealed class FakeIdentity
{
    public const string Secret = "planted-secret-6f2a9c-do-not-leak";

    private readonly object _gate = new();
    private readonly Dictionary<Guid, List<CredentialSummary>> _byTenant = [];

    /// <summary>When set, <c>CreateAsync</c> returns this failure.</summary>
    public Error? CreateFailure { get; set; }

    /// <summary>When set, <c>ListAsync</c> returns this failure.</summary>
    public Error? ListFailure { get; set; }

    /// <summary>When set, <c>RotateAsync</c> returns this failure.</summary>
    public Error? RotateFailure { get; set; }

    /// <summary>When set, <c>RevokeAsync</c> returns this failure.</summary>
    public Error? RevokeFailure { get; set; }

    /// <summary>The tenant id of every call, in order.</summary>
    public List<Guid> CallTenants { get; } = [];

    /// <summary>Whether a transaction was open on the request's DbContext during any call.</summary>
    public bool TransactionWasOpenDuringACall { get; set; }

    public int CallCount { get; set; }

    public IReadOnlyList<CredentialSummary> For(Guid tenantId)
    {
        lock (_gate)
        {
            return _byTenant.TryGetValue(tenantId, out var list) ? [.. list] : [];
        }
    }

    public void Add(Guid tenantId, CredentialSummary summary)
    {
        lock (_gate)
        {
            if (!_byTenant.TryGetValue(tenantId, out var list))
            {
                _byTenant[tenantId] = list = [];
            }

            list.Add(summary);
        }
    }

    public bool Remove(Guid tenantId, string clientId)
    {
        lock (_gate)
        {
            return _byTenant.TryGetValue(tenantId, out var list) && list.RemoveAll(summary => summary.ClientId == clientId) > 0;
        }
    }

    public static void Install(IServiceCollection services, FakeIdentity identity)
    {
        services.AddSingleton(identity);
        services.AddScoped<ITenantClientManager, Manager>();
    }

    private sealed class Manager(FakeIdentity identity, CotejoDbContext db) : ITenantClientManager
    {
        public Task<Result<IssuedCredential>> CreateAsync(
            Guid tenantId, string clientId, string label, CancellationToken cancellationToken)
        {
            Record(tenantId);
            if (identity.CreateFailure is { } failure)
            {
                return Task.FromResult(Result<IssuedCredential>.Failure(failure));
            }

            var createdAt = DateTimeOffset.UtcNow;
            identity.Add(tenantId, new CredentialSummary(clientId, label, createdAt));
            return Task.FromResult(Result<IssuedCredential>.Success(new IssuedCredential(clientId, new ClientSecret(Secret), createdAt)));
        }

        public Task<Result<IReadOnlyList<CredentialSummary>>> ListAsync(Guid tenantId, CancellationToken cancellationToken)
        {
            Record(tenantId);
            return Task.FromResult(identity.ListFailure is { } failure
                ? Result<IReadOnlyList<CredentialSummary>>.Failure(failure)
                : Result<IReadOnlyList<CredentialSummary>>.Success(identity.For(tenantId)));
        }

        public Task<Result<RotatedCredential>> RotateAsync(Guid tenantId, string clientId, CancellationToken cancellationToken)
        {
            Record(tenantId);
            if (identity.RotateFailure is { } failure)
            {
                return Task.FromResult(Result<RotatedCredential>.Failure(failure));
            }

            return Task.FromResult(identity.For(tenantId).Any(summary => summary.ClientId == clientId)
                ? Result<RotatedCredential>.Success(new RotatedCredential(clientId, new ClientSecret(Secret), DateTimeOffset.UtcNow))
                : Result<RotatedCredential>.Failure(Error.NotFound("api_credentials.not_found", "The credential was not found.")));
        }

        public Task<Result> RevokeAsync(Guid tenantId, string clientId, CancellationToken cancellationToken)
        {
            Record(tenantId);
            if (identity.RevokeFailure is { } failure)
            {
                return Task.FromResult(Result.Failure(failure));
            }

            return Task.FromResult(identity.Remove(tenantId, clientId)
                ? Result.Success()
                : Result.Failure(Error.NotFound("api_credentials.not_found", "The credential was not found.")));
        }

        private void Record(Guid tenantId)
        {
            lock (identity)
            {
                identity.CallTenants.Add(tenantId);
                identity.CallCount++;
                if (db.Database.CurrentTransaction is not null)
                {
                    identity.TransactionWasOpenDuringACall = true;
                }
            }
        }
    }
}
