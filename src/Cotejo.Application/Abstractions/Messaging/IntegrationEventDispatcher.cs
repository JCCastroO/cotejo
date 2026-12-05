using System.Collections.Concurrent;
using Cotejo.Domain.Results;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Application.Abstractions.Messaging;

/// <summary>
/// Runs every <see cref="IIntegrationEventHandler{TEvent}"/> registered for an event's runtime type,
/// one after the other, each in a new <see cref="IServiceScope"/> (ADR-0008 section 2), so handlers
/// never share scoped services such as a <c>DbContext</c>, a transaction or a change tracker, and
/// one handler's failure or state does not leak into another.
/// </summary>
/// <remarks>
/// <para>
/// Handler <i>i</i> runs in scope <i>i</i>: the scope resolves the registered handlers and runs only the
/// one at index <i>i</i>, then is disposed. The other handlers are therefore constructed in that scope
/// but never run, so handler constructors must stay cheap and free of side effects (only store their
/// dependencies).
/// </para>
/// <para>
/// Failures are results, never exceptions: a handler that throws, returns a failed
/// <see cref="Result"/> or cannot be resolved is reported as a failed
/// <see cref="IntegrationEventHandlerResult"/> and the next handler still runs. The caller (the relay)
/// logs the failures and keeps the event pending, so it is delivered again.
/// </para>
/// <para>
/// Cancellation of the dispatch token propagates as <see cref="OperationCanceledException"/> and stops
/// the remaining handlers: it is the caller stopping (e.g. host shutdown), not a handler failure. An
/// <see cref="OperationCanceledException"/> thrown while the dispatch token is not cancelled (e.g. a
/// handler's own timeout) is a handler failure.
/// </para>
/// <para>
/// Not part of this class yet (ADR-0008, follow-up tasks): the per-handler transaction and the
/// idempotency guard keyed by <see cref="IIntegrationEvent.EventId"/> and the consumer name.
/// </para>
/// </remarks>
public sealed class IntegrationEventDispatcher(IServiceScopeFactory scopeFactory) : IIntegrationEventDispatcher
{
    private static readonly ConcurrentDictionary<Type, HandlerInvoker> Invokers = new();

    private readonly IServiceScopeFactory _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));

    /// <inheritdoc />
    public async Task<IReadOnlyList<IntegrationEventHandlerResult>> DispatchAsync(
        IIntegrationEvent integrationEvent,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        var invoker = Invokers.GetOrAdd(integrationEvent.GetType(), HandlerInvoker.Create);
        var results = new List<IntegrationEventHandlerResult>();

        // The handler count is known only once the first scope has resolved them.
        for (int index = 0, count = 1; index < count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var scope = _scopeFactory.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                object[] handlers;
                try
                {
                    handlers = scope.ServiceProvider.GetServices(invoker.HandlerServiceType).OfType<object>().ToArray();
                }
                catch (Exception exception)
                {
                    // A handler whose construction fails: report it in place of the handler at this index.
                    results.Add(IntegrationEventHandlerResult.Failure(invoker.HandlerServiceType, null, exception));
                    continue;
                }

                if (index == 0)
                {
                    count = handlers.Length;
                }

                if (index >= handlers.Length)
                {
                    break;
                }

                results.Add(await RunAsync(invoker, handlers[index], integrationEvent, cancellationToken).ConfigureAwait(false));
            }
        }

        return results;
    }

    private static async Task<IntegrationEventHandlerResult> RunAsync(
        HandlerInvoker invoker,
        object handler,
        IIntegrationEvent integrationEvent,
        CancellationToken cancellationToken)
    {
        var handlerType = handler.GetType();
        string? consumerName = null;
        try
        {
            consumerName = invoker.ConsumerName(handler);
            var result = await invoker.HandleAsync(handler, integrationEvent, cancellationToken).ConfigureAwait(false);

            return result.IsSuccess
                ? IntegrationEventHandlerResult.Success(handlerType, consumerName)
                : IntegrationEventHandlerResult.Failure(handlerType, consumerName, $"{result.Error.Code}: {result.Error.Message}");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return IntegrationEventHandlerResult.Failure(handlerType, consumerName, exception);
        }
    }

    /// <summary>Calls the generic handler interface for one event type without reflection at call time.</summary>
    private abstract class HandlerInvoker
    {
        public abstract Type HandlerServiceType { get; }

        public static HandlerInvoker Create(Type eventType) =>
            (HandlerInvoker)Activator.CreateInstance(typeof(HandlerInvoker<>).MakeGenericType(eventType))!;

        public abstract string ConsumerName(object handler);

        public abstract ValueTask<Result> HandleAsync(object handler, IIntegrationEvent integrationEvent, CancellationToken cancellationToken);
    }

    private sealed class HandlerInvoker<TEvent> : HandlerInvoker
        where TEvent : IIntegrationEvent
    {
        public override Type HandlerServiceType => typeof(IIntegrationEventHandler<TEvent>);

        public override string ConsumerName(object handler) => ((IIntegrationEventHandler<TEvent>)handler).ConsumerName;

        public override ValueTask<Result> HandleAsync(object handler, IIntegrationEvent integrationEvent, CancellationToken cancellationToken) =>
            ((IIntegrationEventHandler<TEvent>)handler).HandleAsync((TEvent)integrationEvent, cancellationToken);
    }
}
