using System.Diagnostics;
using Cotejo.Application.Audit;
using Cotejo.Application.Tenancy;
using Cotejo.Application.Tenancy.IntegrationEvents;
using Cotejo.Data.IntegrationTests.Messaging.Fixtures;
using Cotejo.Domain.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Data.IntegrationTests.Audit;

/// <summary>Events and a relay host for the Audit tests: the production Tenancy events and Audit consumers over PostgreSQL.</summary>
internal static class AuditTestHost
{
    public const string ActorSubject = "planted-subject-5521";
    public const string ClientId = "cotejo-tenant-acme-1";
    public const string PlatformClient = "ops-backoffice";

    public static readonly DateTimeOffset At = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);

    public static RelayTestHost Create(string connectionString) =>
        RelayTestHost.Create(connectionString, services => services.AddTenancy().AddAudit());

    public static ApiCredentialOperationRequested CredentialRequested(Guid tenantId, Guid operationId, string action = "create") =>
        new(EntityId.New(), At, tenantId, operationId, action, ClientId, ActorSubject, "user");

    public static ApiCredentialOperationCompleted CredentialCompleted(
        Guid tenantId, Guid operationId, string outcome = "succeeded", string? errorCode = null, string action = "create") =>
        new(EntityId.New(), At.AddSeconds(2), tenantId, operationId, action, ClientId, ActorSubject, "user", outcome, errorCode);

    public static TenantOnboardingRequested OnboardingRequested(Guid tenantId, Guid operationId) =>
        new(EntityId.New(), At, tenantId, operationId, "platform", ActorSubject, PlatformClient);

    public static TenantOnboardingCompleted OnboardingCompleted(Guid tenantId, Guid operationId, string outcome, string? errorCode = null) =>
        new(EntityId.New(), At.AddSeconds(3), tenantId, operationId, "platform", ActorSubject, PlatformClient, outcome, errorCode);

    /// <summary>A listener that makes the relay's dispatch activities real, as OpenTelemetry does in the Api.</summary>
    public sealed class OutboxListener : IDisposable
    {
        private readonly ActivityListener _listener = new()
        {
            ShouldListenTo = source => source.Name == "Cotejo.Outbox",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
        };

        public OutboxListener() => ActivitySource.AddActivityListener(_listener);

        public void Dispose() => _listener.Dispose();
    }
}
