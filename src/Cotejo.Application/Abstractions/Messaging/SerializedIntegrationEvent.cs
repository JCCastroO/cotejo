namespace Cotejo.Application.Abstractions.Messaging;

/// <summary>
/// An integration event as stored in the outbox: the registered event name (outbox <c>type</c> column)
/// and the System.Text.Json payload (outbox <c>payload</c> column, <c>jsonb</c>).
/// </summary>
/// <param name="Type">The stable event name, e.g. <c>ledger.charge-recorded.v1</c>. Never a CLR name.</param>
/// <param name="Payload">The JSON payload, written with <see cref="IntegrationEventRegistry.SerializerOptions"/>.</param>
public sealed record SerializedIntegrationEvent(string Type, string Payload);
