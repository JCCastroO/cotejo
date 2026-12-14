using System.Reflection;
using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Abstractions.MultiTenancy;
using Cotejo.Application.Abstractions.Persistence;
using Cotejo.Application.Tenancy;
using Cotejo.Application.Tenancy.IntegrationEvents;
using Cotejo.Application.Tenancy.Onboarding;
using Cotejo.Application.Tenancy.Platform;
using Cotejo.Domain.Results;
using Cotejo.Domain.Tenancy;
using Microsoft.Extensions.Logging.Testing;

namespace Cotejo.Application.UnitTests.Tenancy;

/// <summary>
/// An in-memory world behind <see cref="OnboardTenantHandler"/>: repositories, unit of work, outbox and identity provider
/// that record one journal. Staged rows become visible only on commit, like a transaction.
/// </summary>
internal sealed class OnboardingHarness
{
    public const string Caller = "cotejo-backoffice-ops";
    public const string Subject = "planted-subject-5521";
    public const string LegalName = "Planted Legal Name Ltda";
    public const string CnpjMasked = "11.222.333/0001-81";
    public const string CnpjDigits = "11222333000181";
    public const string Email = "Planted.Admin@Example.test";
    public const string FirstName = "Plantedfirst";
    public const string LastName = "Plantedlast";
    public const string Key = "key-planted-77";

    public OnboardingHarness()
    {
        Clock = new ManualClock(new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero));
        Registry = new IntegrationEventRegistry();
        Registry.Register<TenantOnboardingRequested>("tenancy.tenant-onboarding-requested.v1");
        Registry.Register<TenantOnboardingCompleted>("tenancy.tenant-onboarding-completed.v1");
        Registry.Register<TenantOnboarded>("tenancy.tenant-onboarded.v1");
        Provisioner = new FakeProvisioner(Journal);
    }

    public List<string> Journal { get; } = [];

    public ManualClock Clock { get; }

    public IntegrationEventRegistry Registry { get; }

    public FakeProvisioner Provisioner { get; }

    public FakeLogger<OnboardTenantHandler> Logger { get; } = new();

    public List<Tenant> Tenants { get; } = [];

    public List<OnboardingRequest> Requests { get; } = [];

    public List<IIntegrationEvent> Committed { get; } = [];

    /// <summary>When set, the next commit throws it before writing anything (a rolled-back transaction).</summary>
    public Exception? NextCommitFailure { get; set; }

    public IEnumerable<string> CommittedPayloads => Committed.Select(e => Registry.Serialize(e).Payload);

    public OnboardTenantHandler Handler()
    {
        var staged = new Staged();
        return new OnboardTenantHandler(
            new FakeTenants(this, staged),
            new FakeRequests(this, staged),
            Provisioner,
            new FakeOutbox(staged),
            new FakeUnitOfWork(this, staged),
            new FakeActor(),
            Clock,
            Logger);
    }

    public static OnboardTenantCommand Command(
        string? key = Key,
        string? legalName = LegalName,
        string? cnpj = CnpjMasked,
        string? email = Email,
        string? first = FirstName,
        string? last = LastName) => new(key, legalName, cnpj, email, first, last);

    public async Task<Result<OnboardTenantResult>> SendAsync(OnboardTenantCommand? command = null) =>
        await Handler().Handle(command ?? Command(), CancellationToken.None);

    /// <summary>Lets the lease of the stored requests expire.</summary>
    public void ExpireLeases() => Clock.Advance(OnboardTenantHandler.LeaseDuration + TimeSpan.FromSeconds(1));

    public T Single<T>() where T : IIntegrationEvent => Committed.OfType<T>().Should().ContainSingle().Subject;

    private sealed class Staged
    {
        public List<Tenant> Tenants { get; } = [];

        public List<OnboardingRequest> Requests { get; } = [];

        public List<IIntegrationEvent> Events { get; } = [];
    }

    private sealed class FakeTenants(OnboardingHarness world, Staged staged) : ITenantRepository
    {
        public void Add(Tenant tenant) => staged.Tenants.Add(tenant);

        public Task<Tenant?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(world.Tenants.SingleOrDefault(t => t.Id == id));

        public Task<Tenant?> FindByCnpjAsync(Cnpj cnpj, CancellationToken cancellationToken)
        {
            world.Journal.Add("find-cnpj");
            return Task.FromResult(world.Tenants.SingleOrDefault(t => t.Cnpj == cnpj));
        }

        public Task<IReadOnlyList<Tenant>> ListAsync(int skip, int take, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task SaveChangesAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FakeRequests(OnboardingHarness world, Staged staged) : IOnboardingRequestRepository
    {
        private static readonly PropertyInfo LeaseUntil = typeof(OnboardingRequest).GetProperty(nameof(OnboardingRequest.LeaseUntil))!;

        public void Add(OnboardingRequest request) => staged.Requests.Add(request);

        public Task<OnboardingRequest?> FindAsync(string callerClientId, string idempotencyKey, CancellationToken cancellationToken)
        {
            world.Journal.Add("find-request");
            return Task.FromResult(world.Requests.SingleOrDefault(
                r => r.CallerClientId == callerClientId && r.IdempotencyKey == idempotencyKey));
        }

        public Task<bool> TryTakeLeaseAsync(Guid id, DateTimeOffset now, TimeSpan leaseDuration, CancellationToken cancellationToken)
        {
            var request = world.Requests.Single(r => r.Id == id);
            if (request.Status != OnboardingRequestStatus.Pending || request.LeaseUntil > now)
            {
                return Task.FromResult(false);
            }

            LeaseUntil.SetValue(request, now + leaseDuration);
            world.Journal.Add("take-lease");
            return Task.FromResult(true);
        }

        public Task SaveChangesAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FakeOutbox(Staged staged) : IOutbox
    {
        public void Enqueue(IIntegrationEvent evt, string aggregateType, Guid aggregateId) => staged.Events.Add(evt);
    }

    private sealed class FakeUnitOfWork(OnboardingHarness world, Staged staged) : IUnitOfWork
    {
        public Task CommitAsync(CancellationToken cancellationToken)
        {
            if (world.NextCommitFailure is { } failure)
            {
                world.NextCommitFailure = null;
                world.Journal.Add("commit:failed");
                staged.Tenants.Clear();
                staged.Requests.Clear();
                staged.Events.Clear(); // the rolled-back rows are discarded, like the tracker of the real unit of work
                throw failure;
            }

            world.Journal.Add("commit");
            world.Tenants.AddRange(staged.Tenants);
            world.Requests.AddRange(staged.Requests);
            world.Committed.AddRange(staged.Events);
            staged.Tenants.Clear();
            staged.Requests.Clear();
            staged.Events.Clear();
            return Task.CompletedTask;
        }
    }

    private sealed class FakeActor : ICurrentActor
    {
        public ActorKind Kind => ActorKind.Platform;

        public string Subject => OnboardingHarness.Subject;

        public string? ClientId => Caller;
    }
}

internal sealed class ManualClock(DateTimeOffset now) : TimeProvider
{
    private DateTimeOffset _now = now;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>An identity provider that records its calls and fails the operations it is told to, once each.</summary>
internal sealed class FakeProvisioner(List<string> journal) : ITenantAdminProvisioner
{
    private readonly Dictionary<string, Error> _failures = [];
    private readonly Dictionary<string, (string Id, Guid OnboardingId)> _users = [];
    private int _sequence;

    public int Calls { get; private set; }

    public int Creates { get; private set; }

    public int Invites { get; private set; }

    public int Deletes { get; private set; }

    public int UserCount => _users.Count;

    /// <summary>Another onboarding's user already holds this e-mail (lower-case).</summary>
    public HashSet<string> ForeignEmails { get; } = [];

    /// <summary>Makes the next call of <paramref name="operation"/> (<c>create</c>, <c>assign</c>, <c>invite</c>) fail.</summary>
    public void FailNext(string operation, Error error) => _failures[operation] = error;

    public Task<Result<TenantAdminUser>> CreateOrAdoptAsync(TenantAdminRequest request, CancellationToken cancellationToken)
    {
        Calls++;
        journal.Add("kc:create");
        if (Take("create") is { } failure)
        {
            return Task.FromResult<Result<TenantAdminUser>>(failure);
        }

        var email = request.Email.ToLowerInvariant();
        if (ForeignEmails.Contains(email))
        {
            return Task.FromResult<Result<TenantAdminUser>>(
                Error.Conflict(ITenantAdminProvisioner.AdminEmailTakenCode, "taken"));
        }

        if (!_users.TryGetValue(email, out var user))
        {
            Creates++;
            user = ($"kc-user-{++_sequence}", request.OnboardingId);
            _users[email] = user;
        }

        return Task.FromResult<Result<TenantAdminUser>>(new TenantAdminUser(user.Id, request.TenantId, user.OnboardingId));
    }

    public Task<Result> AssignTenantAdminRoleAsync(string userId, Guid onboardingId, CancellationToken cancellationToken)
    {
        Calls++;
        journal.Add("kc:assign");
        return Task.FromResult(Take("assign") is { } failure ? Result.Failure(failure) : Result.Success());
    }

    public Task<Result> SendInviteAsync(string userId, Guid onboardingId, CancellationToken cancellationToken)
    {
        Calls++;
        journal.Add("kc:invite");
        if (Take("invite") is { } failure)
        {
            return Task.FromResult(Result.Failure(failure));
        }

        Invites++;
        return Task.FromResult(Result.Success());
    }

    public Task<Result<TenantAdminUser>> GetAsync(string userId, CancellationToken cancellationToken)
    {
        Calls++;
        throw new NotSupportedException();
    }

    public Task<Result> DeleteAsync(string userId, Guid onboardingId, CancellationToken cancellationToken)
    {
        Calls++;
        Deletes++;
        journal.Add("kc:delete");
        return Task.FromResult(Result.Success());
    }

    private Error? Take(string operation) => _failures.Remove(operation, out var error) ? error : null;
}
