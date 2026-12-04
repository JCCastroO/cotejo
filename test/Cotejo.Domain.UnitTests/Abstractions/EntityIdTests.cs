using Cotejo.Domain.Abstractions;

namespace Cotejo.Domain.UnitTests.Abstractions;

public class EntityIdTests
{
    private const int Count = 1000;

    [Fact]
    public void New_OnTheSystemClock_Produces1000Valid_TimeOrderedUniqueIds()
    {
        var before = TruncateToMilliseconds(DateTimeOffset.UtcNow);
        var ids = Enumerable.Range(0, Count).Select(_ => EntityId.New()).ToList();
        var after = DateTimeOffset.UtcNow;

        AssertValidSequence(ids, before, after);
    }

    [Fact]
    public void New_WithATimeProvider_Produces1000Valid_TimeOrderedUniqueIds()
    {
        // 0.25 ms per read: several ids share a millisecond, so ids within one millisecond are
        // random (not monotonic) while their timestamps stay equal.
        var start = new DateTimeOffset(2026, 12, 4, 10, 30, 0, TimeSpan.Zero);
        var clock = new SteppingTimeProvider(start, TimeSpan.FromTicks(2_500));

        var ids = Enumerable.Range(0, Count).Select(_ => EntityId.New(clock)).ToList();

        AssertValidSequence(ids, start, clock.Current);
        ids.Select(Uuid.TimestampOf).Distinct().Count().Should().BeLessThan(Count, "ids share milliseconds");
    }

    [Fact]
    public void New_WithATimestamp_EncodesThatMillisecond()
    {
        var timestamp = new DateTimeOffset(2026, 12, 4, 10, 30, 0, 123, TimeSpan.Zero).AddTicks(4_567);

        var id = EntityId.New(timestamp);

        Uuid.VersionOf(id).Should().Be(7);
        Uuid.TimestampOf(id).Should().Be(TruncateToMilliseconds(timestamp));
    }

    [Fact]
    public void New_WithATimestampInAnotherOffset_EncodesTheSameInstant()
    {
        var utc = new DateTimeOffset(2026, 12, 4, 10, 30, 0, 123, TimeSpan.Zero);
        var saoPaulo = utc.ToOffset(TimeSpan.FromHours(-3));

        Uuid.TimestampOf(EntityId.New(saoPaulo)).Should().Be(utc);
    }

    [Fact]
    public void New_WithANullTimeProvider_Throws()
    {
        var act = () => EntityId.New((TimeProvider)null!);

        act.Should().Throw<ArgumentNullException>();
    }

    private static void AssertValidSequence(List<Guid> ids, DateTimeOffset before, DateTimeOffset after)
    {
        ids.Should().HaveCount(Count).And.OnlyHaveUniqueItems();
        ids.Should().AllSatisfy(id =>
        {
            Uuid.VersionOf(id).Should().Be(7, "the version nibble of {0} must be 7", id);
            Uuid.VariantBitsOf(id).Should().Be(0b10, "the RFC 9562 variant of {0} must be 10", id);
        });

        var timestamps = ids.Select(Uuid.TimestampOf).ToList();
        timestamps.Should().BeInAscendingOrder("timestamps of sequential ids never go back");
        timestamps.Should().AllSatisfy(timestamp => timestamp.Should().BeOnOrAfter(before).And.BeOnOrBefore(after));
    }

    private static DateTimeOffset TruncateToMilliseconds(DateTimeOffset value) =>
        DateTimeOffset.FromUnixTimeMilliseconds(value.ToUnixTimeMilliseconds());

    /// <summary>Test clock that moves forward by a fixed step on every read.</summary>
    private sealed class SteppingTimeProvider(DateTimeOffset start, TimeSpan step) : TimeProvider
    {
        private DateTimeOffset _next = start;

        /// <summary>The last value returned (the start before the first read).</summary>
        public DateTimeOffset Current { get; private set; } = start;

        public override DateTimeOffset GetUtcNow()
        {
            Current = _next;
            _next += step;
            return Current;
        }
    }
}
