using DotNet.Testcontainers.Builders;

namespace Cotejo.Data.IntegrationTests.Infrastructure;

// These tests exercise the guard in isolation, so they need neither Docker nor the PostgreSQL fixture.
public sealed class DockerGuardTests
{
    private static readonly TimeSpan ShortTimeout = TimeSpan.FromMilliseconds(200);

    [Fact]
    public async Task StartAsync_returns_the_started_resource_when_startup_succeeds()
    {
        var result = await DockerGuard.StartAsync(_ => Task.FromResult("started"), TimeSpan.FromSeconds(5));

        result.Should().Be("started");
    }

    [Fact]
    public async Task StartAsync_throws_a_clear_message_when_the_docker_endpoint_is_unavailable()
    {
        var dockerError = new DockerUnavailableException("Docker is either not running or misconfigured.");

        var act = () => DockerGuard.StartAsync<string>(_ => throw dockerError, TimeSpan.FromSeconds(5));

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
            ShortTimeout);

        var thrown = await act.Should().ThrowAsync<DockerNotAvailableException>()
            .WithMessage($"{DockerGuard.NotAvailableMessage}*");
        thrown.Which.Message.Should().Contain("did not start within");
    }

    [Fact]
    public async Task StartAsync_does_not_wait_for_startup_that_ignores_cancellation()
    {
        var neverCompletes = new TaskCompletionSource<string>();

        var act = () => DockerGuard.StartAsync(_ => neverCompletes.Task, ShortTimeout);

        await act.Should().ThrowAsync<DockerNotAvailableException>();
    }

    [Fact]
    public async Task StartAsync_lets_unrelated_failures_propagate_unchanged()
    {
        var failure = new InvalidOperationException("boom");

        var act = () => DockerGuard.StartAsync<string>(_ => throw failure, TimeSpan.FromSeconds(5));

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(failure);
    }
}
