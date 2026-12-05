namespace Cotejo.Application.Abstractions.Messaging;

/// <summary>
/// How long the outbox relay waits before trying a failed message again (task #33): exponential
/// backoff, <c>baseDelay * 2^(attempts - 1)</c>, capped at <c>maxDelay</c>. A pure, deterministic
/// function (no jitter, no clock), so a relay implementation adds it to its own "now".
/// </summary>
public static class OutboxRetryBackoff
{
    /// <summary>The delay before the next try of a message that has failed <paramref name="attempts"/> times.</summary>
    /// <param name="attempts">Failed attempts so far, including the one just recorded; at least 1.</param>
    /// <param name="baseDelay">The delay after the first failure; positive.</param>
    /// <param name="maxDelay">The cap; at least <paramref name="baseDelay"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException">An argument is outside the range above.</exception>
    public static TimeSpan Delay(int attempts, TimeSpan baseDelay, TimeSpan maxDelay)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(attempts, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(baseDelay, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxDelay, baseDelay);

        // Double until the cap is reached; at most ~63 iterations for any positive tick count, no overflow.
        var delay = baseDelay;
        for (var attempt = 1; attempt < attempts; attempt++)
        {
            if (delay >= maxDelay - delay)
            {
                return maxDelay;
            }

            delay += delay;
        }

        return delay;
    }
}
