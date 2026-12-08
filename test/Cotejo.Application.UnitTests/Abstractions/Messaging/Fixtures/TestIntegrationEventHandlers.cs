using System.Collections.Concurrent;
using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Ledger.IntegrationEvents;
using Cotejo.Domain.Results;

namespace Cotejo.Application.UnitTests.Abstractions.Messaging.Fixtures;

/// <summary>A scoped service: one instance per DI scope, so its id identifies the scope a handler ran in.</summary>
public sealed class ScopeProbe : IDisposable
{
    public Guid Id { get; } = Guid.NewGuid();

    public bool IsDisposed { get; private set; }

    public void Dispose() => IsDisposed = true;
}

/// <summary>What a test handler saw when it ran.</summary>
public sealed record HandlerRun(string ConsumerName, ScopeProbe Scope, IIntegrationEvent Event, CancellationToken CancellationToken);

/// <summary>Singleton journal of handler runs, in execution order.</summary>
public sealed class DispatchJournal
{
    private readonly ConcurrentQueue<HandlerRun> _runs = new();

    public IReadOnlyList<HandlerRun> Runs => [.. _runs];

    public void Record(HandlerRun run) => _runs.Enqueue(run);
}

/// <summary>Base for test handlers: records the run, then does what the derived handler says.</summary>
public abstract class RecordingHandler<TEvent>(DispatchJournal journal, ScopeProbe scope) : IIntegrationEventHandler<TEvent>
    where TEvent : IIntegrationEvent
{
    public abstract string ConsumerName { get; }

    public ValueTask<Result> HandleAsync(TEvent integrationEvent, CancellationToken cancellationToken)
    {
        journal.Record(new HandlerRun(ConsumerName, scope, integrationEvent, cancellationToken));
        return Handle(cancellationToken);
    }

    protected virtual ValueTask<Result> Handle(CancellationToken cancellationToken) => ValueTask.FromResult(Result.Success());
}

public sealed class FirstChargeHandler(DispatchJournal journal, ScopeProbe scope)
    : RecordingHandler<TestChargeRecorded>(journal, scope)
{
    public const string Name = "reconciliation.first-charge";

    public override string ConsumerName => Name;
}

public sealed class SecondChargeHandler(DispatchJournal journal, ScopeProbe scope)
    : RecordingHandler<TestChargeRecorded>(journal, scope)
{
    public const string Name = "closing.second-charge";

    public override string ConsumerName => Name;
}

/// <summary>Singleton journal of the tenant each <see cref="TenantProbeChargeHandler"/> saw.</summary>
public sealed class TenantJournal
{
    private readonly ConcurrentQueue<Guid> _tenants = new();

    public IReadOnlyList<Guid> Tenants => [.. _tenants];

    public void Record(Guid tenantId) => _tenants.Enqueue(tenantId);
}

/// <summary>
/// Reads <see cref="Cotejo.Application.Abstractions.MultiTenancy.ITenantContext"/> in its constructor, so it
/// only builds when the dispatcher set the tenant before resolving the handler.
/// </summary>
public sealed class TenantProbeChargeHandler : IIntegrationEventHandler<TestChargeRecorded>
{
    public const string Name = "ledger.tenant-probe-charge";

    private readonly Guid _tenantId;
    private readonly TenantJournal _journal;

    public TenantProbeChargeHandler(Cotejo.Application.Abstractions.MultiTenancy.ITenantContext tenant, TenantJournal journal)
    {
        _tenantId = tenant.TenantId;
        _journal = journal;
    }

    public string ConsumerName => Name;

    public ValueTask<Result> HandleAsync(TestChargeRecorded integrationEvent, CancellationToken cancellationToken)
    {
        _journal.Record(_tenantId);
        return ValueTask.FromResult(Result.Success());
    }
}

public sealed class ThrowingChargeHandler(DispatchJournal journal, ScopeProbe scope)
    : RecordingHandler<TestChargeRecorded>(journal, scope)
{
    public const string Name = "insights.throwing-charge";
    public const string Message = "the handler blew up";

    public override string ConsumerName => Name;

    protected override ValueTask<Result> Handle(CancellationToken cancellationToken) =>
        throw new InvalidOperationException(Message);
}

public sealed class FailedResultChargeHandler(DispatchJournal journal, ScopeProbe scope)
    : RecordingHandler<TestChargeRecorded>(journal, scope)
{
    public const string Name = "audit.failed-result-charge";
    public static readonly Error Error = Error.Conflict("charge.conflict", "the charge conflicts");

    public override string ConsumerName => Name;

    protected override ValueTask<Result> Handle(CancellationToken cancellationToken) =>
        ValueTask.FromResult(Result.Failure(Error));
}

/// <summary>Throws an <see cref="OperationCanceledException"/> of its own (e.g. an internal timeout), not the dispatch token's.</summary>
public sealed class OwnTimeoutChargeHandler(DispatchJournal journal, ScopeProbe scope)
    : RecordingHandler<TestChargeRecorded>(journal, scope)
{
    public const string Name = "insights.own-timeout-charge";

    public override string ConsumerName => Name;

    protected override ValueTask<Result> Handle(CancellationToken cancellationToken)
    {
        using var ownTimeout = new CancellationTokenSource();
        ownTimeout.Cancel();
        throw new OperationCanceledException("the handler's own timeout elapsed", ownTimeout.Token);
    }
}

/// <summary>Cancels the dispatch token through <see cref="CancelSwitch"/> and then honours it, as a host shutting down would.</summary>
public sealed class CancellingChargeHandler(DispatchJournal journal, ScopeProbe scope, CancelSwitch cancelSwitch)
    : RecordingHandler<TestChargeRecorded>(journal, scope)
{
    public const string Name = "audit.cancelling-charge";

    public override string ConsumerName => Name;

    protected override ValueTask<Result> Handle(CancellationToken cancellationToken)
    {
        cancelSwitch.Source.Cancel();
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Result.Success());
    }
}

/// <summary>Singleton holding the dispatch token's source, so a handler can cancel the dispatch mid-way.</summary>
public sealed class CancelSwitch : IDisposable
{
    public CancellationTokenSource Source { get; } = new();

    public void Dispose() => Source.Dispose();
}

/// <summary>A handler whose construction fails, so the DI container cannot resolve it.</summary>
public sealed class UnresolvableChargeHandler : IIntegrationEventHandler<TestChargeRecorded>
{
    public const string Message = "cannot construct the handler";

    public UnresolvableChargeHandler() => throw new InvalidOperationException(Message);

    public string ConsumerName => "audit.unresolvable-charge";

    public ValueTask<Result> HandleAsync(TestChargeRecorded integrationEvent, CancellationToken cancellationToken) =>
        ValueTask.FromResult(Result.Success());
}

/// <summary>Handles a different event type; must never run for <see cref="TestChargeRecorded"/>.</summary>
public sealed class ChargeCancelledHandler(DispatchJournal journal, ScopeProbe scope)
    : RecordingHandler<TestChargeCancelled>(journal, scope)
{
    public const string Name = "reconciliation.charge-cancelled";

    public override string ConsumerName => Name;
}

/// <summary>Counts its constructions, to prove a scope builds only the handler it runs.</summary>
public sealed class CountingChargeHandler : RecordingHandler<TestChargeRecorded>
{
    private static int _constructions;

    public CountingChargeHandler(DispatchJournal journal, ScopeProbe scope)
        : base(journal, scope) => Interlocked.Increment(ref _constructions);

    public const string Name = "insights.counting-charge";

    public static int Constructions => Volatile.Read(ref _constructions);

    public override string ConsumerName => Name;

    public static void ResetConstructions() => Interlocked.Exchange(ref _constructions, 0);
}

/// <summary>A scoped dependency whose disposal throws.</summary>
public sealed class DisposeFailingDependency : IDisposable
{
    public const string Message = "disposing the dependency failed";

    public void Dispose() => throw new InvalidOperationException(Message);
}

/// <summary>Succeeds, but its scope's disposal throws.</summary>
public sealed class DisposeFailingChargeHandler(DispatchJournal journal, ScopeProbe scope, DisposeFailingDependency dependency)
    : RecordingHandler<TestChargeRecorded>(journal, scope)
{
    public const string Name = "audit.dispose-failing-charge";

    public DisposeFailingDependency Dependency { get; } = dependency;

    public override string ConsumerName => Name;
}

/// <summary>Throws, and its scope's disposal throws too.</summary>
public sealed class ThrowingDisposeFailingChargeHandler(DispatchJournal journal, ScopeProbe scope, DisposeFailingDependency dependency)
    : RecordingHandler<TestChargeRecorded>(journal, scope)
{
    public const string Name = "audit.throwing-dispose-failing-charge";
    public const string Message = "the handler failed before disposal";

    public DisposeFailingDependency Dependency { get; } = dependency;

    public override string ConsumerName => Name;

    protected override ValueTask<Result> Handle(CancellationToken cancellationToken) =>
        throw new InvalidOperationException(Message);
}

/// <summary>One class handling two event types.</summary>
public sealed class TwoEventsHandler : IIntegrationEventHandler<TestChargeRecorded>, IIntegrationEventHandler<TestChargeCancelled>
{
    public string ConsumerName => "reconciliation.two-events";

    public ValueTask<Result> HandleAsync(TestChargeRecorded integrationEvent, CancellationToken cancellationToken) =>
        ValueTask.FromResult(Result.Success());

    public ValueTask<Result> HandleAsync(TestChargeCancelled integrationEvent, CancellationToken cancellationToken) =>
        ValueTask.FromResult(Result.Success());
}
