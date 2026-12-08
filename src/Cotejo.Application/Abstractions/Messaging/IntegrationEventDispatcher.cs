using System.Collections.Concurrent;
using Cotejo.Application.Abstractions.MultiTenancy;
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
/// Handlers come from the <see cref="IntegrationEventHandlerRegistry"/>, filled by
/// <see cref="IntegrationEventServiceCollectionExtensions.AddIntegrationEventHandler{TEvent, THandler}"/>.
/// Each scope resolves exactly one handler by its concrete type, so a handler that cannot be
/// constructed fails only its own delivery. A handler registered only as
/// <c>IIntegrationEventHandler&lt;TEvent&gt;</c> through plain DI is not dispatched.
/// </para>
/// <para>
/// Failures are results, never exceptions: a handler that throws, returns a failed
/// <see cref="Result"/>, cannot be resolved, or whose scope throws while being disposed is reported as
/// a failed <see cref="IntegrationEventHandlerResult"/> and the next handler still runs. When a handler
/// has already failed, a disposal error does not replace that first cause. The caller (the relay)
/// logs the failures and keeps the event pending, so it is delivered again.
/// </para>
/// <para>
/// Cancellation of the dispatch token propagates as <see cref="OperationCanceledException"/> and stops
/// the remaining handlers: it is the caller stopping (e.g. host shutdown), not a handler failure. The
/// scope is still disposed; a disposal error at that point is dropped so the cancellation wins. An
/// <see cref="OperationCanceledException"/> thrown while the dispatch token is not cancelled (e.g. a
/// handler's own timeout) is a handler failure.
/// </para>
/// <para>
/// Every handler runs through the <see cref="IConsumerExecution"/> resolved in its own scope (task #32),
/// keyed by the handler's stable <see cref="IIntegrationEventHandler{TEvent}.ConsumerName"/> and the
/// event's <see cref="IIntegrationEvent.EventId"/>: the guard wraps the handler in its own transaction
/// and skips it when that consumer already processed the event. A guard that cannot be resolved fails
/// the handler's delivery; a handler never runs unguarded. A skipped handler is a success.
/// </para>
/// <para>
/// In each handler scope, before the handler is resolved, the dispatcher sets <see cref="ITenantContext"/> from
/// the event's <see cref="IIntegrationEvent.TenantId"/> (ADR-0012 section 2): background work has no token. The
/// actor is left unset. An event with an empty tenant fails its handlers. The tenant is never logged.
/// </para>
/// </remarks>
public sealed class IntegrationEventDispatcher : IIntegrationEventDispatcher
{
    private static readonly ConcurrentDictionary<Type, HandlerInvoker> Invokers = new();

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IntegrationEventHandlerRegistry _handlers;

    /// <summary>Creates the dispatcher.</summary>
    public IntegrationEventDispatcher(IServiceScopeFactory scopeFactory, IntegrationEventHandlerRegistry handlers)
    {
        ArgumentNullException.ThrowIfNull(scopeFactory);
        ArgumentNullException.ThrowIfNull(handlers);
        _scopeFactory = scopeFactory;
        _handlers = handlers;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<IntegrationEventHandlerResult>> DispatchAsync(
        IIntegrationEvent integrationEvent,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        var eventType = integrationEvent.GetType();
        var handlerTypes = _handlers.GetHandlerTypes(eventType);
        if (handlerTypes.Count == 0)
        {
            return [];
        }

        var invoker = Invokers.GetOrAdd(eventType, HandlerInvoker.Create);
        var results = new List<IntegrationEventHandlerResult>(handlerTypes.Count);
        foreach (var handlerType in handlerTypes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(await RunInOwnScopeAsync(invoker, handlerType, integrationEvent, cancellationToken).ConfigureAwait(false));
        }

        return results;
    }

    private async Task<IntegrationEventHandlerResult> RunInOwnScopeAsync(
        HandlerInvoker invoker,
        Type handlerType,
        IIntegrationEvent integrationEvent,
        CancellationToken cancellationToken)
    {
        var scope = _scopeFactory.CreateAsyncScope();
        IntegrationEventHandlerResult result;
        try
        {
            result = await RunAsync(invoker, scope.ServiceProvider, handlerType, integrationEvent, cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            // Only the caller's cancellation gets here (RunAsync turns everything else into a result).
            await DisposeIgnoringErrorsAsync(scope).ConfigureAwait(false);
            throw;
        }

        try
        {
            await scope.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            if (result.IsSuccess)
            {
                result = IntegrationEventHandlerResult.Failure(handlerType, result.ConsumerName, exception);
            }
        }

        return result;
    }

    private static async Task<IntegrationEventHandlerResult> RunAsync(
        HandlerInvoker invoker,
        IServiceProvider services,
        Type handlerType,
        IIntegrationEvent integrationEvent,
        CancellationToken cancellationToken)
    {
        string? consumerName = null;
        try
        {
            // Background work has no token: the tenant comes from the event itself (ADR-0012 section 2), and is
            // set before the handler is resolved so its dependencies see ITenantContext. Never logged.
            services.GetRequiredService<ITenantContextSetter>().Set(integrationEvent.TenantId);
            var handler = services.GetRequiredService(handlerType);
            consumerName = invoker.ConsumerName(handler);
            var guard = services.GetRequiredService<IConsumerExecution>();
            var result = await guard.RunOnceAsync(
                consumerName,
                integrationEvent.EventId,
                token => invoker.HandleAsync(handler, integrationEvent, token),
                cancellationToken).ConfigureAwait(false);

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

    private static async ValueTask DisposeIgnoringErrorsAsync(AsyncServiceScope scope)
    {
        try
        {
            await scope.DisposeAsync().ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The caller's cancellation is already propagating; it takes precedence.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    /// <summary>Calls the generic handler interface for one event type without reflection at call time.</summary>
    private abstract class HandlerInvoker
    {
        public static HandlerInvoker Create(Type eventType) =>
            (HandlerInvoker)Activator.CreateInstance(typeof(HandlerInvoker<>).MakeGenericType(eventType))!;

        public abstract string ConsumerName(object handler);

        public abstract ValueTask<Result> HandleAsync(object handler, IIntegrationEvent integrationEvent, CancellationToken cancellationToken);
    }

    private sealed class HandlerInvoker<TEvent> : HandlerInvoker
        where TEvent : IIntegrationEvent
    {
        public override string ConsumerName(object handler) => ((IIntegrationEventHandler<TEvent>)handler).ConsumerName;

        public override ValueTask<Result> HandleAsync(object handler, IIntegrationEvent integrationEvent, CancellationToken cancellationToken) =>
            ((IIntegrationEventHandler<TEvent>)handler).HandleAsync((TEvent)integrationEvent, cancellationToken);
    }
}
