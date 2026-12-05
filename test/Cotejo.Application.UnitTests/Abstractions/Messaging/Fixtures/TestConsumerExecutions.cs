using System.Collections.Concurrent;
using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Domain.Results;

namespace Cotejo.Application.UnitTests.Abstractions.Messaging.Fixtures;

/// <summary>One call of <see cref="IConsumerExecution.RunOnceAsync"/> seen by a test double.</summary>
public sealed record ConsumerExecutionCall(string ConsumerName, Guid EventId, ScopeProbe Scope);

/// <summary>Singleton journal of <see cref="ConsumerExecutionCall"/>s, in call order.</summary>
public sealed class ConsumerExecutionJournal
{
    private readonly ConcurrentQueue<ConsumerExecutionCall> _calls = new();

    public IReadOnlyList<ConsumerExecutionCall> Calls => [.. _calls];

    public void Record(ConsumerExecutionCall call) => _calls.Enqueue(call);
}

/// <summary>Scoped guard double that records the call and always runs the handler.</summary>
public sealed class PassThroughConsumerExecution(ConsumerExecutionJournal journal, ScopeProbe scope) : IConsumerExecution
{
    public async Task<Result> RunOnceAsync(
        string consumerName,
        Guid eventId,
        Func<CancellationToken, ValueTask<Result>> handle,
        CancellationToken cancellationToken)
    {
        journal.Record(new ConsumerExecutionCall(consumerName, eventId, scope));
        return await handle(cancellationToken);
    }
}

/// <summary>Scoped guard double that records the call and skips the handler, as for an already processed key.</summary>
public sealed class SkippingConsumerExecution(ConsumerExecutionJournal journal, ScopeProbe scope) : IConsumerExecution
{
    public Task<Result> RunOnceAsync(
        string consumerName,
        Guid eventId,
        Func<CancellationToken, ValueTask<Result>> handle,
        CancellationToken cancellationToken)
    {
        journal.Record(new ConsumerExecutionCall(consumerName, eventId, scope));
        return Task.FromResult(Result.Success());
    }
}
