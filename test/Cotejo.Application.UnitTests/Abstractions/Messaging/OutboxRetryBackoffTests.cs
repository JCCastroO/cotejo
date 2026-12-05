using Cotejo.Application.Abstractions.Messaging;

namespace Cotejo.Application.UnitTests.Abstractions.Messaging;

/// <summary>
/// Task #33: <see cref="OutboxRetryBackoff"/> is a pure, deterministic exponential backoff with a cap.
/// </summary>
public sealed class OutboxRetryBackoffTests
{
    private static readonly TimeSpan BaseDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaxDelay = TimeSpan.FromMinutes(15);

    [Theory]
    [InlineData(1, 5)]
    [InlineData(2, 10)]
    [InlineData(3, 20)]
    [InlineData(4, 40)]
    [InlineData(5, 80)]
    [InlineData(6, 160)]
    [InlineData(7, 320)]
    [InlineData(8, 640)]
    public void Doubles_the_base_delay_for_each_attempt_below_the_cap(int attempts, int expectedSeconds)
    {
        OutboxRetryBackoff.Delay(attempts, BaseDelay, MaxDelay).Should().Be(TimeSpan.FromSeconds(expectedSeconds));
    }

    [Theory]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(20)]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(1_000)]
    [InlineData(int.MaxValue)]
    public void Is_capped_at_the_max_delay(int attempts)
    {
        OutboxRetryBackoff.Delay(attempts, BaseDelay, MaxDelay).Should().Be(MaxDelay);
    }

    [Fact]
    public void Reaches_the_cap_exactly_when_the_doubling_equals_it()
    {
        OutboxRetryBackoff.Delay(3, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(4)).Should().Be(TimeSpan.FromSeconds(4));
        OutboxRetryBackoff.Delay(4, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(4)).Should().Be(TimeSpan.FromSeconds(4));
    }

    [Fact]
    public void Never_decreases_as_attempts_grow()
    {
        var delays = Enumerable.Range(1, 100).Select(attempts => OutboxRetryBackoff.Delay(attempts, BaseDelay, MaxDelay)).ToList();

        delays.Should().BeInAscendingOrder();
        delays.Should().OnlyContain(delay => delay >= BaseDelay && delay <= MaxDelay);
    }

    [Fact]
    public void Returns_the_same_delay_for_the_same_input()
    {
        OutboxRetryBackoff.Delay(4, BaseDelay, MaxDelay).Should().Be(OutboxRetryBackoff.Delay(4, BaseDelay, MaxDelay));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Rejects_attempts_below_one(int attempts)
    {
        var act = () => OutboxRetryBackoff.Delay(attempts, BaseDelay, MaxDelay);

        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("attempts");
    }

    [Fact]
    public void Rejects_a_base_delay_that_is_not_positive()
    {
        var act = () => OutboxRetryBackoff.Delay(1, TimeSpan.Zero, MaxDelay);

        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("baseDelay");
    }

    [Fact]
    public void Rejects_a_max_delay_below_the_base_delay()
    {
        var act = () => OutboxRetryBackoff.Delay(1, BaseDelay, TimeSpan.FromSeconds(1));

        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("maxDelay");
    }
}
