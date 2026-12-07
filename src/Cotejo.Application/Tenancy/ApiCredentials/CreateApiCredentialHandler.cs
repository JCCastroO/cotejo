using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Abstractions.MultiTenancy;
using Cotejo.Application.Abstractions.Persistence;
using Cotejo.Application.Abstractions.Telemetry;
using Cotejo.Application.Tenancy.IntegrationEvents;
using Cotejo.Domain.Abstractions;
using Cotejo.Domain.Results;
using Mediator;
using Microsoft.Extensions.Logging;

namespace Cotejo.Application.Tenancy.ApiCredentials;

/// <summary>
/// Creates an API credential (ADR-0013 sections 5 and 7). Order: validate the label; commit the
/// <c>requested</c> event; check the tenant's limit and call the identity provider; commit the <c>completed</c>
/// event. No transaction is open while the identity provider is called. If the first commit fails the exception
/// escapes (500) and the provider is never called. If the second fails after the provider succeeded, the credential
/// is not undone: one Error is logged and the secret is still returned.
/// </summary>
public sealed partial class CreateApiCredentialHandler(
    ITenantContext tenant,
    ITenantClientManager clients,
    IOutbox outbox,
    IUnitOfWork unitOfWork,
    ApiCredentialLimit limit,
    TimeProvider timeProvider,
    ILogger<CreateApiCredentialHandler> logger)
    : IRequestHandler<CreateApiCredentialCommand, Result<IssuedCredential>>
{
    public const string LimitReachedCode = "api_credentials.limit_reached";
    public const string AggregateType = "ApiCredential";

    public async ValueTask<Result<IssuedCredential>> Handle(
        CreateApiCredentialCommand request, CancellationToken cancellationToken)
    {
        var label = ApiCredentialLabel.Validate(request.Label);
        if (label.IsFailure)
        {
            return label.Error;
        }

        var tenantId = tenant.TenantId;
        var clientId = CredentialClientId.Generate();
        var operationId = EntityId.New(timeProvider);

        // Transaction 1: the intent. If it fails, the exception escapes and the provider is never called.
        outbox.Enqueue(
            new ApiCredentialOperationRequested(
                EntityId.New(timeProvider),
                timeProvider.GetUtcNow(),
                tenantId,
                operationId,
                ApiCredentialActions.Create,
                clientId,
                request.ActorSubject,
                request.ActorPrincipalType),
            AggregateType,
            operationId);
        await unitOfWork.CommitAsync(cancellationToken).ConfigureAwait(false);

        // No transaction is open from here until the outcome is committed.
        var result = await CreateAtProviderAsync(tenantId, clientId, label.Value, cancellationToken).ConfigureAwait(false);

        // Transaction 2: the outcome. Its failure never changes the response (the provider already acted).
        try
        {
            outbox.Enqueue(
                new ApiCredentialOperationCompleted(
                    EntityId.New(timeProvider),
                    timeProvider.GetUtcNow(),
                    tenantId,
                    operationId,
                    ApiCredentialActions.Create,
                    clientId,
                    request.ActorSubject,
                    request.ActorPrincipalType,
                    result.IsSuccess ? ApiCredentialOutcomes.Succeeded : ApiCredentialOutcomes.Failed,
                    result.IsSuccess ? null : result.Error.Code),
                AggregateType,
                operationId);
            await unitOfWork.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogCompletionNotRecorded(logger, operationId, ApiCredentialActions.Create, clientId);
        }

        return result;
    }

    private async Task<Result<IssuedCredential>> CreateAtProviderAsync(
        Guid tenantId, string clientId, string label, CancellationToken cancellationToken)
    {
        var existing = await clients.ListAsync(tenantId, cancellationToken).ConfigureAwait(false);
        if (existing.IsFailure)
        {
            return existing.Error;
        }

        if (existing.Value.Count >= limit.MaxPerTenant)
        {
            return Error.Conflict(LimitReachedCode, "The tenant reached its API credential limit.");
        }

        return await clients.CreateAsync(tenantId, clientId, label, cancellationToken).ConfigureAwait(false);
    }

    [LoggerMessage(
        EventId = ApplicationLogEvents.ApiCredentialCompletionNotRecorded,
        Level = LogLevel.Error,
        Message = "API credential operation {OperationId} ({Action}, client {ClientId}) ran but its completion could not be recorded; outcome unknown to audit")]
    private static partial void LogCompletionNotRecorded(ILogger logger, Guid operationId, string action, string clientId);
}
