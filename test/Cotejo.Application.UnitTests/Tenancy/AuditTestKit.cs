using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Abstractions.MultiTenancy;
using Cotejo.Application.Abstractions.Persistence;
using Cotejo.Application.Tenancy.ApiCredentials;
using Cotejo.Application.Tenancy.IntegrationEvents;
using Microsoft.Extensions.Logging.Testing;

namespace Cotejo.Application.UnitTests.Tenancy;

/// <summary>Fakes behind <see cref="ApiCredentialAudit"/>: an outbox and unit of work that record into one journal.</summary>
internal sealed class AuditHarness
{
    public const string ActorSubject = "planted-subject-8842";
    public static readonly Guid TenantId = Guid.Parse("00000000-5eed-0000-0000-000000000001");

    public AuditHarness()
    {
        Outbox = new RecordingOutbox(Journal, Staged);
        UnitOfWork = new RecordingUnitOfWork(Journal, Staged, Committed);
        Registry = new IntegrationEventRegistry();
        Registry.Register<ApiCredentialOperationRequested>("tenancy.api-credential-operation-requested.v1");
        Registry.Register<ApiCredentialOperationCompleted>("tenancy.api-credential-operation-completed.v1");
        Clock = new FixedClock(new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero));
    }

    public List<string> Journal { get; } = [];

    public List<IIntegrationEvent> Staged { get; } = [];

    /// <summary>The events whose commit succeeded.</summary>
    public List<IIntegrationEvent> Committed { get; } = [];

    public RecordingOutbox Outbox { get; }

    public RecordingUnitOfWork UnitOfWork { get; }

    public IntegrationEventRegistry Registry { get; }

    public FixedClock Clock { get; }

    public FakeLogger<ApiCredentialAudit> Logger { get; } = new();

    public ApiCredentialAudit Audit(ActorKind kind = ActorKind.User) =>
        new(Outbox, UnitOfWork, new FixedTenant(), new FixedActor(kind), Clock, Logger);

    /// <summary>The wire payloads of every committed event.</summary>
    public IEnumerable<string> CommittedPayloads => Committed.Select(e => Registry.Serialize(e).Payload);

    public sealed class RecordingOutbox(List<string> journal, List<IIntegrationEvent> staged) : IOutbox
    {
        public Exception? EnqueueFailure { get; set; }

        public void Enqueue(IIntegrationEvent evt, string aggregateType, Guid aggregateId)
        {
            if (EnqueueFailure is { } failure)
            {
                throw failure;
            }

            journal.Add(evt switch
            {
                ApiCredentialOperationRequested => "stage:requested",
                ApiCredentialOperationCompleted => "stage:completed",
                _ => "stage:other",
            });
            staged.Add(evt);
        }
    }

    public sealed class RecordingUnitOfWork(List<string> journal, List<IIntegrationEvent> staged, List<IIntegrationEvent> committed)
        : IUnitOfWork
    {
        private int _commits;

        /// <summary>The 1-based commits that throw (1 = before the provider call, 2 = after it).</summary>
        public HashSet<int> FailingCommits { get; } = [];

        /// <summary>Every commit throws.</summary>
        public bool FailAll { get; set; }

        public Task CommitAsync(CancellationToken cancellationToken)
        {
            _commits++;
            if (FailAll || FailingCommits.Contains(_commits))
            {
                journal.Add($"commit{_commits}:failed");
                staged.Clear();
                throw new InvalidOperationException("planted db failure with secret-ish text 99-planted");
            }

            journal.Add($"commit{_commits}");
            committed.AddRange(staged);
            staged.Clear();
            return Task.CompletedTask;
        }
    }

    private sealed class FixedTenant : ITenantContext
    {
        public Guid TenantId => AuditHarness.TenantId;

        public bool TryGetTenantId(out Guid tenantId)
        {
            tenantId = TenantId;
            return true;
        }
    }

    private sealed class FixedActor(ActorKind kind) : ICurrentActor
    {
        public ActorKind Kind => kind;

        public string Subject => ActorSubject;

        public string? ClientId => "web";
    }
}

internal sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
