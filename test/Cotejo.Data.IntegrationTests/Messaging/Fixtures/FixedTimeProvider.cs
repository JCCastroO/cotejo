namespace Cotejo.Data.IntegrationTests.Messaging.Fixtures;

/// <summary>A clock frozen at <paramref name="utcNow"/>.</summary>
public sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => utcNow;
}
