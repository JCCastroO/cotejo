namespace Cotejo.Application.Abstractions.Messaging;

/// <summary>
/// The outcome of delivering one integration event to one handler, as reported by
/// <see cref="IIntegrationEventDispatcher.DispatchAsync"/>.
/// </summary>
public sealed record IntegrationEventHandlerResult
{
    private IntegrationEventHandlerResult(Type handlerType, string? consumerName, string? errorMessage, Exception? exception)
    {
        HandlerType = handlerType;
        ConsumerName = consumerName;
        ErrorMessage = errorMessage;
        Exception = exception;
    }

    /// <summary>
    /// The concrete handler type, or the handler service type
    /// (<c>IIntegrationEventHandler&lt;TEvent&gt;</c>) when the handler could not be resolved.
    /// </summary>
    public Type HandlerType { get; }

    /// <summary>The handler's stable consumer name; <see langword="null"/> when the handler could not be resolved.</summary>
    public string? ConsumerName { get; }

    /// <summary><see langword="true"/> when the handler returned a successful result.</summary>
    public bool IsSuccess => ErrorMessage is null;

    /// <summary>
    /// Why the handler failed: the exception message, or <c>code: message</c> of the failed result it
    /// returned. <see langword="null"/> on success.
    /// </summary>
    public string? ErrorMessage { get; }

    /// <summary>The exception the handler (or its resolution) threw, for logging; <see langword="null"/> otherwise.</summary>
    public Exception? Exception { get; }

    /// <summary>A handler that returned a successful result.</summary>
    public static IntegrationEventHandlerResult Success(Type handlerType, string consumerName)
    {
        ArgumentNullException.ThrowIfNull(handlerType);
        ArgumentNullException.ThrowIfNull(consumerName);
        return new(handlerType, consumerName, null, null);
    }

    /// <summary>A handler that returned a failed result.</summary>
    public static IntegrationEventHandlerResult Failure(Type handlerType, string? consumerName, string errorMessage)
    {
        ArgumentNullException.ThrowIfNull(handlerType);
        ArgumentNullException.ThrowIfNull(errorMessage);
        return new(handlerType, consumerName, errorMessage, null);
    }

    /// <summary>A handler that threw, or could not be resolved.</summary>
    public static IntegrationEventHandlerResult Failure(Type handlerType, string? consumerName, Exception exception)
    {
        ArgumentNullException.ThrowIfNull(handlerType);
        ArgumentNullException.ThrowIfNull(exception);
        return new(handlerType, consumerName, exception.Message, exception);
    }
}
