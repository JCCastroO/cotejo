using Cotejo.Application.Abstractions.Messaging;

namespace Cotejo.Application.Tenancy.IntegrationEvents;

/// <summary>
/// Business event: a tenant finished onboarding and is Active (ADR-0014 section 8). Registered as
/// <c>tenancy.tenant-onboarded.v1</c>; other modules may consume it. Carries the tenant id and status only.
/// </summary>
/// <param name="EventId">Unique id of this event (UUID v7).</param>
/// <param name="OccurredAt">When the tenant became Active (UTC).</param>
/// <param name="TenantId">The new tenant.</param>
/// <param name="Status">The tenant status, <c>active</c>.</param>
public sealed record TenantOnboarded(Guid EventId, DateTimeOffset OccurredAt, Guid TenantId, string Status) : IIntegrationEvent;
