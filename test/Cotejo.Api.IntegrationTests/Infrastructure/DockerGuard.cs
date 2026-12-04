using DotNet.Testcontainers.Builders;

namespace Cotejo.Api.IntegrationTests.Infrastructure;

/// <summary>
/// Wraps container startup so a missing or unresponsive Docker engine fails fast with a clear
/// message instead of an obscure Testcontainers error or a hung test run.
/// </summary>
/// <remarks>
/// Duplicated from <c>Cotejo.Data.IntegrationTests</c>, <c>Cotejo.Cache.IntegrationTests</c> and
/// <c>Cotejo.Transport.IntegrationTests</c> on purpose: ADR-0004 lets a test project reference only
/// the project under test, so there is no shared test-support project.
/// </remarks>
public static class DockerGuard
{
    public const string NotAvailableMessage =
        "Docker is not available: the Api integration tests need a running Docker engine.";

    public const string StartupTimedOutMessage =
        "An Api integration-test container did not start in time.";

    /// <summary>
    /// Runs <paramref name="start"/> and returns its result. Translates a Testcontainers
    /// <see cref="DockerUnavailableException"/> into a <see cref="DockerNotAvailableException"/>, and
    /// stops waiting (cancelling <paramref name="start"/>) once <paramref name="timeout"/> elapses,
    /// throwing a <see cref="ContainerStartupTimeoutException"/>. If the startup ignores the
    /// cancellation and finishes later, its result is disposed. Any other failure propagates unchanged.
    /// </summary>
    /// <param name="image">The container image, named in the timeout message (a first pull may be slow).</param>
    public static async Task<T> StartAsync<T>(
        Func<CancellationToken, Task<T>> start, TimeSpan timeout, string image)
    {
        using var timeoutSource = new CancellationTokenSource(timeout);
        Task<T>? startTask = null;

        try
        {
            startTask = start(timeoutSource.Token);

            // WaitAsync bounds the wait even if the startup code ignores the cancellation token.
            return await startTask.WaitAsync(timeout);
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
            if (startTask is not null)
            {
                _ = DisposeWhenStartedAsync(startTask);
            }

            throw new ContainerStartupTimeoutException(
                $"{StartupTimedOutMessage} It did not start within {timeout.TotalSeconds:0.###} seconds. "
                + "Either the Docker engine is not running or not responsive, or the first pull of image "
                + $"'{image}' is slow; run 'docker pull {image}' and run the tests again.",
                exception);
        }
    }

    // A startup that ignored the cancellation may still finish after the timeout; dispose what it
    // produced so the container does not outlive the run (Ryuk would reap it, but only at the end).
    private static async Task DisposeWhenStartedAsync<T>(Task<T> startTask)
    {
        try
        {
            switch (await startTask.ConfigureAwait(false))
            {
                case IAsyncDisposable asyncDisposable:
                    await asyncDisposable.DisposeAsync().ConfigureAwait(false);
                    break;
                case IDisposable disposable:
                    disposable.Dispose();
                    break;
            }
        }
        catch
        {
            // The late startup failed or could not be disposed; the timeout was already reported.
        }
    }
}

/// <summary>Thrown when the integration-test containers cannot be started because Docker is unavailable.</summary>
public sealed class DockerNotAvailableException(string message, Exception innerException)
    : Exception(message, innerException);

/// <summary>Thrown when an integration-test container does not start within the allowed time.</summary>
public sealed class ContainerStartupTimeoutException(string message, Exception innerException)
    : Exception(message, innerException);
