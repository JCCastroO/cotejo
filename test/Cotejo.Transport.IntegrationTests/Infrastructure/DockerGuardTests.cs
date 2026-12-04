using DotNet.Testcontainers.Builders;

namespace Cotejo.Transport.IntegrationTests.Infrastructure;

// These tests exercise the guard in isolation, so they need neither Docker nor the RabbitMQ fixture.
public sealed class DockerGuardTests
{
    private const string Image = "docker.io/library/rabbitmq:test";
    private static readonly TimeSpan ShortTimeout = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan GenerousTimeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task StartAsync_returns_the_started_resource_when_startup_succeeds()
    {
        var result = await DockerGuard.StartAsync(_ => Task.FromResult("started"), GenerousTimeout, Image);

        result.Should().Be("started");
    }

    [Fact]
    public async Task StartAsync_throws_a_clear_message_when_the_docker_endpoint_is_unavailable()
    {
        var dockerError = new DockerUnavailableException("Docker is either not running or misconfigured.");

        var act = () => DockerGuard.StartAsync<string>(_ => throw dockerError, GenerousTimeout, Image);

        var thrown = await act.Should().ThrowAsync<DockerNotAvailableException>();
        thrown.Which.Message.Should().StartWith(DockerGuard.NotAvailableMessage);
        thrown.Which.InnerException.Should().BeSameAs(dockerError);
    }

    [Fact]
    public async Task StartAsync_fails_with_a_clear_message_instead_of_hanging_when_startup_does_not_finish()
    {
        var act = () => DockerGuard.StartAsync<string>(
            async cancellationToken =>
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
                return "never";
            },
            ShortTimeout,
            Image);

        var thrown = await act.Should().ThrowAsync<ContainerStartupTimeoutException>()
            .WithMessage($"{DockerGuard.StartupTimedOutMessage}*");
        thrown.Which.Message.Should().Contain("did not start within");
    }

    [Fact]
    public async Task StartAsync_timeout_message_mentions_a_possibly_slow_first_image_pull()
    {
        var neverCompletes = new TaskCompletionSource<string>();

        var act = () => DockerGuard.StartAsync(_ => neverCompletes.Task, ShortTimeout, Image);

        var thrown = await act.Should().ThrowAsync<ContainerStartupTimeoutException>();
        thrown.Which.Message.Should().Contain("not running or not responsive")
            .And.Contain($"first pull of image '{Image}'")
            .And.Contain($"docker pull {Image}");
    }

    [Fact]
    public async Task StartAsync_does_not_wait_for_startup_that_ignores_cancellation()
    {
        var neverCompletes = new TaskCompletionSource<string>();

        var act = () => DockerGuard.StartAsync(_ => neverCompletes.Task, ShortTimeout, Image);

        await act.Should().ThrowAsync<ContainerStartupTimeoutException>();
    }

    [Fact]
    public async Task StartAsync_disposes_a_resource_that_finishes_starting_after_the_timeout()
    {
        var lateStartup = new TaskCompletionSource<FakeContainer>(TaskCreationOptions.RunContinuationsAsynchronously);
        var container = new FakeContainer();

        var act = () => DockerGuard.StartAsync(_ => lateStartup.Task, ShortTimeout, Image);
        await act.Should().ThrowAsync<ContainerStartupTimeoutException>();

        lateStartup.SetResult(container);

        var disposed = await Task.WhenAny(container.Disposed, Task.Delay(GenerousTimeout)) == container.Disposed;
        disposed.Should().BeTrue("a container that starts after the timeout must not outlive the test run");
    }

    [Fact]
    public async Task StartAsync_lets_unrelated_failures_propagate_unchanged()
    {
        var failure = new InvalidOperationException("boom");

        var act = () => DockerGuard.StartAsync<string>(_ => throw failure, GenerousTimeout, Image);

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(failure);
    }

    private sealed class FakeContainer : IAsyncDisposable
    {
        private readonly TaskCompletionSource _disposed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Disposed => _disposed.Task;

        public ValueTask DisposeAsync()
        {
            _disposed.TrySetResult();
            return ValueTask.CompletedTask;
        }
    }
}
