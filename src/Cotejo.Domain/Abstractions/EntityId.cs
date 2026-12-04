namespace Cotejo.Domain.Abstractions;

/// <summary>
/// The only factory of entity ids: UUID v7 (RFC 9562), the only caller of
/// <see cref="Guid.CreateVersion7(DateTimeOffset)"/> in <c>src/</c> (checked by the architecture
/// tests).
/// </summary>
/// <remarks>
/// The id carries a millisecond Unix timestamp followed by random bits, so ids sort roughly by
/// creation time (index locality in PostgreSQL) but are <b>not</b> monotonic within one
/// millisecond: they are not an ordering guarantee.
/// </remarks>
public static class EntityId
{
    /// <summary>Creates an id stamped with the current system time.</summary>
    public static Guid New() => New(TimeProvider.System);

    /// <summary>Creates an id stamped with <paramref name="timeProvider"/>'s current UTC time.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="timeProvider"/> is <see langword="null"/>.</exception>
    public static Guid New(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        return New(timeProvider.GetUtcNow());
    }

    /// <summary>Creates an id stamped with <paramref name="timestamp"/>, truncated to milliseconds.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="timestamp"/> is before the Unix epoch.</exception>
    public static Guid New(DateTimeOffset timestamp) => Guid.CreateVersion7(timestamp);
}
