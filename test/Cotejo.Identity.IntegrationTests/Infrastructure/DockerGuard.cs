using DotNet.Testcontainers.Builders;

namespace Cotejo.Identity.IntegrationTests.Infrastructure;

/// <summary>
/// Wraps container startup so a missing or unresponsive Docker engine fails fast with a clear
/// message instead of an obscure Testcontainers error or a hung test run.
/// </summary>
public static class DockerGuard
{
    public const string NotAvailableMessage =
        "Docker is not available: the Identity integration tests need a running Docker engine.";

    /// <summary>
    /// Runs <paramref name="start"/> and returns its result. Translates a Testcontainers
    /// <see cref="DockerUnavailableException"/> into a <see cref="DockerNotAvailableException"/>, and
    /// stops waiting (cancelling <paramref name="start"/>) once <paramref name="timeout"/> elapses.
    /// Any other failure propagates unchanged.
    /// </summary>
    public static async Task<T> StartAsync<T>(Func<CancellationToken, Task<T>> start, TimeSpan timeout)
    {
        using var timeoutSource = new CancellationTokenSource(timeout);

        try
        {
            // WaitAsync bounds the wait even if the startup code ignores the cancellation token.
            return await start(timeoutSource.Token).WaitAsync(timeout);
        }
        catch (DockerUnavailableException exception)
        {
            throw new DockerNotAvailableException(
                $"{NotAvailableMessage} Start Docker and run the tests again. Cause: {exception.Message}",
                exception);
        }
        catch (Exception exception) when (exception is TimeoutException
            || (exception is OperationCanceledException && timeoutSource.IsCancellationRequested))
        {
            throw new DockerNotAvailableException(
                $"{NotAvailableMessage} The container did not start within {timeout.TotalSeconds:0.###} seconds; "
                + "check that the Docker engine is running and responsive.",
                exception);
        }
    }
}

/// <summary>Thrown when the integration-test containers cannot be started because Docker is unavailable.</summary>
public sealed class DockerNotAvailableException(string message, Exception innerException)
    : Exception(message, innerException);
