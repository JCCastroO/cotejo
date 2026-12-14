using Cotejo.Application;
using Cotejo.Application.Abstractions.MultiTenancy;
using Cotejo.Application.Abstractions.Persistence;
using Cotejo.Application.Tenancy.Onboarding;
using Cotejo.Application.Tenancy.Platform;
using Cotejo.Data.IntegrationTests.Messaging.Fixtures;
using Cotejo.Domain.Results;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Cotejo.Data.IntegrationTests.Tenancy;

/// <summary>
/// The production wiring of <c>AddData()</c> and <c>AddApplication()</c> on a migrated PostgreSQL database, with a platform
/// actor and no tenant context (like a platform request), a fake identity provider, a manual clock and a unit of work that
/// injects faults. Each <see cref="SendAsync"/> runs in a scope of its own, like one request.
/// </summary>
internal sealed class OnboardingTestHost : IAsyncDisposable
{
    public const string Caller = "cotejo-backoffice-ops";
    public const string Subject = "planted-subject-5521";
    public const string LegalName = "Planted Legal Name Ltda";
    public const string CnpjMasked = "11.222.333/0001-81";
    public const string CnpjDigits = "11222333000181";
    public const string OtherCnpjMasked = "00.000.000/0001-91";
    public const string Email = "Planted.Admin@Example.test";
    public const string FirstName = "Plantedfirst";
    public const string LastName = "Plantedlast";
    public const string Key = "key-planted-77";

    private readonly MigratedDatabase _database;
    private readonly ServiceProvider _provider;

    private OnboardingTestHost(MigratedDatabase database, ServiceProvider provider, ManualClock clock, TestProvisioner provisioner, CommitFaults faults)
    {
        _database = database;
        _provider = provider;
        Clock = clock;
        Provisioner = provisioner;
        Faults = faults;
    }

    public ManualClock Clock { get; }

    public TestProvisioner Provisioner { get; }

    public CommitFaults Faults { get; }

    public string ConnectionString => _database.ConnectionString;

    public static async Task<OnboardingTestHost> CreateAsync(string adminConnectionString)
    {
        var database = await MigratedDatabase.CreateAsync(adminConnectionString, "onboarding_steps");
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero));
        var provisioner = new TestProvisioner();
        var faults = new CommitFaults();

        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"ConnectionStrings:{DependencyInjection.ConnectionName}"] = database.ConnectionString,
        });
        builder.Services.AddLogging();
        builder.Services.AddMetrics();
        builder.Services.AddSingleton<TimeProvider>(clock);
        builder.Services.AddSingleton<ITenantAdminProvisioner>(provisioner);
        builder.AddData();
        builder.Services.AddApplication();

        var unitOfWork = builder.Services.Single(descriptor => descriptor.ServiceType == typeof(IUnitOfWork));
        builder.Services.Remove(unitOfWork);
        builder.Services.AddScoped<IUnitOfWork>(sp => new FaultInjectingUnitOfWork(
            (IUnitOfWork)ActivatorUtilities.CreateInstance(sp, unitOfWork.ImplementationType!), faults));

        return new OnboardingTestHost(
            database, builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true }), clock, provisioner, faults);
    }

    public static OnboardTenantCommand Command(
        string? key = Key,
        string? cnpj = CnpjMasked,
        string? email = Email) => new(key, LegalName, cnpj, email, FirstName, LastName);

    public async Task<Result<OnboardTenantResult>> SendAsync(OnboardTenantCommand? command = null, ActorKind actor = ActorKind.Platform)
    {
        await using var scope = _provider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ICurrentActorSetter>().Set(actor, Subject, Caller);
        scope.ServiceProvider.GetRequiredService<ITenantContext>().TryGetTenantId(out _).Should().BeFalse("a platform request has no tenant");
        var handler = scope.ServiceProvider.GetRequiredService<OnboardTenantHandler>();
        return await handler.Handle(command ?? Command(), CancellationToken.None);
    }

    /// <summary>Lets the lease of a Pending request expire, so a retry resumes it.</summary>
    public void ExpireLeases() => Clock.Advance(OnboardTenantHandler.LeaseDuration + TimeSpan.FromSeconds(1));

    public Task<long> CountAsync(string sql) => ScalarAsync<long>(sql);

    public async Task<T> ScalarAsync<T>(string sql)
    {
        await using var connection = new NpgsqlConnection(_database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    public Task<long> OutboxCountAsync(string type) =>
        CountAsync($"select count(*) from messaging.outbox_messages where type = '{type}'");

    public async Task<List<string>> OutboxPayloadsAsync()
    {
        await using var connection = new NpgsqlConnection(_database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("select payload::text from messaging.outbox_messages", connection);
        await using var reader = await command.ExecuteReaderAsync();
        var payloads = new List<string>();
        while (await reader.ReadAsync())
        {
            payloads.Add(reader.GetString(0));
        }

        return payloads;
    }

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        await _database.DisposeAsync();
    }
}

internal sealed class ManualClock(DateTimeOffset now) : TimeProvider
{
    private DateTimeOffset _now = now;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>Plants a failure in the n-th commit of an attempt, before it reaches the database or after it did.</summary>
internal sealed class CommitFaults
{
    private int _commits;
    private TaskCompletionSource? _gate;
    private int _gateParticipants;
    private int _arrived;

    /// <summary>The 1-based commit (1 = transaction 1, 2 = user id, 3 = invite_sent_at, 4 = transaction 2) that throws once.</summary>
    public int? FailCommit { get; set; }

    /// <summary>When <see langword="true"/>, the failing commit throws after the database committed it.</summary>
    public bool FailAfterCommit { get; set; }

    /// <summary>
    /// Holds the first commit of each of the next <paramref name="participants"/> scopes until all arrived, so the calls
    /// run their idempotency and CNPJ checks before any of them commits.
    /// </summary>
    public void GateFirstCommits(int participants)
    {
        _gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _gateParticipants = participants;
        _arrived = 0;
    }

    public void Reset()
    {
        _commits = 0;
        FailCommit = null;
        FailAfterCommit = false;
    }

    internal int NextCommit() => Interlocked.Increment(ref _commits);

    internal async Task PassGateAsync()
    {
        if (_gate is { } gate)
        {
            if (Interlocked.Increment(ref _arrived) >= _gateParticipants)
            {
                gate.TrySetResult();
            }

            await gate.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }
    }
}

internal sealed class FaultInjectingUnitOfWork(IUnitOfWork inner, CommitFaults faults) : IUnitOfWork
{
    private bool _first = true;

    public async Task CommitAsync(CancellationToken cancellationToken)
    {
        if (_first)
        {
            _first = false;
            await faults.PassGateAsync();
        }

        var number = faults.NextCommit();
        var fails = faults.FailCommit == number;
        if (fails && !faults.FailAfterCommit)
        {
            faults.FailCommit = null;
            throw new InvalidOperationException("planted database failure with secret-ish text 99-planted");
        }

        await inner.CommitAsync(cancellationToken);
        if (fails)
        {
            faults.FailCommit = null;
            throw new InvalidOperationException("planted failure after the commit");
        }
    }
}

/// <summary>A thread-safe fake identity provider that creates or adopts by onboarding id, like the real adapter.</summary>
internal sealed class TestProvisioner : ITenantAdminProvisioner
{
    private readonly object _gate = new();
    private readonly Dictionary<string, (string Id, Guid OnboardingId)> _users = [];
    private readonly Dictionary<string, Error> _failures = [];
    private int _calls;
    private int _creates;
    private int _invites;
    private int _deletes;

    public int Calls => Volatile.Read(ref _calls);

    public int UserCount
    {
        get
        {
            lock (_gate)
            {
                return _users.Count;
            }
        }
    }

    public int Invites => Volatile.Read(ref _invites);

    public int Deletes => Volatile.Read(ref _deletes);

    public int Creates => Volatile.Read(ref _creates);

    /// <summary>Makes the next call of <paramref name="operation"/> (<c>create</c>, <c>create-lost</c>, <c>assign</c>, <c>invite</c>) fail.</summary>
    public void FailNext(string operation, Error error)
    {
        lock (_gate)
        {
            _failures[operation] = error;
        }
    }

    public Task<Result<TenantAdminUser>> CreateOrAdoptAsync(TenantAdminRequest request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        lock (_gate)
        {
            if (_failures.Remove("create", out var failure))
            {
                return Task.FromResult<Result<TenantAdminUser>>(failure);
            }

            var email = request.Email.ToLowerInvariant();
            if (!_users.TryGetValue(email, out var user))
            {
                Interlocked.Increment(ref _creates);
                user = ($"kc-user-{_users.Count + 1}", request.OnboardingId);
                _users[email] = user;
            }

            // The user exists at the provider, but the answer never reached Cotejo.
            return _failures.Remove("create-lost", out var lost)
                ? Task.FromResult<Result<TenantAdminUser>>(lost)
                : Task.FromResult<Result<TenantAdminUser>>(new TenantAdminUser(user.Id, request.TenantId, user.OnboardingId));
        }
    }

    public Task<Result> AssignTenantAdminRoleAsync(string userId, Guid onboardingId, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        lock (_gate)
        {
            return Task.FromResult(_failures.Remove("assign", out var failure) ? Result.Failure(failure) : Result.Success());
        }
    }

    public Task<Result> SendInviteAsync(string userId, Guid onboardingId, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        lock (_gate)
        {
            if (_failures.Remove("invite", out var failure))
            {
                return Task.FromResult(Result.Failure(failure));
            }
        }

        Interlocked.Increment(ref _invites);
        return Task.FromResult(Result.Success());
    }

    public Task<Result<TenantAdminUser>> GetAsync(string userId, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        throw new NotSupportedException();
    }

    public Task<Result> DeleteAsync(string userId, Guid onboardingId, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        Interlocked.Increment(ref _deletes);
        return Task.FromResult(Result.Success());
    }
}
