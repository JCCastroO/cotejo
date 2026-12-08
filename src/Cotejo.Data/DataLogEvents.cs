namespace Cotejo.Data;

/// <summary>
/// Event ids of <c>Cotejo.Data</c> log messages, kept in one place so duplicates are visible in review
/// (ADR-0010 section 3: range 3000-3999). Messaging uses 3000-3099.
/// </summary>
internal static class DataLogEvents
{
    public const int OutboxMessageUndeliverable = 3000;

    public const int OutboxHandlerFailed = 3001;

    public const int OutboxMessageDeadLettered = 3002;

    public const int OutboxMessageProcessed = 3003;

    public const int OutboxMessageHandled = 3004;

    public const int OutboxRelayStarted = 3010;

    public const int OutboxRelayStopped = 3011;

    public const int OutboxRelayCancelledWith = 3012;

    public const int OutboxRelayTickFailed = 3013;

    public const int ConsumerDeliverySkipped = 3020;

    public const int DevelopmentSeeded = 3030;

    public const int TenantFilterBypassed = 3040;
}
