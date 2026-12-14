using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Cotejo.Application.Tenancy;
using Cotejo.Domain.Results;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly;

namespace Cotejo.Identity.Tenancy;

/// <summary>
/// Keycloak Admin REST API implementation of <see cref="ITenantClientManager"/> (ADR-0013 section 4), over a
/// typed <see cref="HttpClient"/> whose pipeline adds the provisioner token and the resilience rules (no retry of
/// POST, PUT or DELETE). Every Keycloak failure becomes a <see cref="Result{T}"/> error; no response body is
/// ever logged or put in an error message, and no Keycloak type leaves this class.
/// </summary>
internal sealed partial class KeycloakTenantClientManager(
    HttpClient httpClient,
    IOptions<IdentityOptions> options,
    TimeProvider timeProvider,
    ILogger<KeycloakTenantClientManager> logger) : ITenantClientManager
{
    internal const string ManagedAttribute = "cotejo.managed";
    internal const string CreatedAtAttribute = "cotejo.created_at";
    internal const string AccessTokenLifespanAttribute = "access.token.lifespan";
    internal const int AccessTokenLifespanSeconds = 300;
    internal const string TenantIdClaim = "tenant_id";
    internal const string PrincipalTypeClaim = "principal_type";
    internal const string ServicePrincipalType = "service";
    internal const string Audience = "cotejo-api";
    internal const string IntegrationRole = "cotejo-api.integration";
    internal const string HardcodedClaimMapper = "oidc-hardcoded-claim-mapper";
    internal const string HardcodedRoleMapper = "oidc-hardcoded-role-mapper";
    internal const string AudienceMapper = "oidc-audience-mapper";

    internal const string UnavailableCode = "identity.unavailable";
    internal const string UnexpectedCode = "identity.unexpected_response";
    internal const string ClientIdConflictCode = "api_credentials.client_id_conflict";
    internal const string NotFoundCode = "api_credentials.not_found";
    internal const string InvalidRequestCode = "api_credentials.invalid_request";

    private const int PageSize = 100;

    private string ClientsPath => $"admin/realms/{Uri.EscapeDataString(options.Value.Realm)}/clients";

    public async Task<Result<IssuedCredential>> CreateAsync(
        Guid tenantId,
        string clientId,
        string label,
        CancellationToken cancellationToken)
    {
        if (!CredentialClientId.IsValid(clientId) || string.IsNullOrWhiteSpace(label) || tenantId == Guid.Empty)
        {
            return Error.Validation(InvalidRequestCode, "The credential request is not valid.");
        }

        var createdAt = timeProvider.GetUtcNow();
        var representation = BuildRepresentation(tenantId, clientId, label, createdAt);

        string internalId;
        using (var response = await TrySendAsync(
            "create",
            () => new HttpRequestMessage(HttpMethod.Post, ClientsPath)
            {
                Content = JsonContent.Create(representation, KeycloakJsonContext.Default.KeycloakClientRepresentation),
            },
            cancellationToken).ConfigureAwait(false))
        {
            if (response.Response?.StatusCode == HttpStatusCode.Created)
            {
                var located = LastSegment(response.Response.Headers.Location);
                if (located is null)
                {
                    // No Location header: the client exists, so the lookup below finds it.
                    located = await LookUpAsync(tenantId, clientId, cancellationToken).ConfigureAwait(false);
                }

                if (located is null)
                {
                    return Error.Unavailable(UnavailableCode, "The identity provider did not confirm the new credential.");
                }

                internalId = located;
            }
            else if (response.Response?.StatusCode == HttpStatusCode.Conflict)
            {
                return Error.Conflict(ClientIdConflictCode, "A credential with this client id already exists.");
            }
            else
            {
                var failure = response.Failure ?? ErrorFor("create", response.Response!.StatusCode);
                if (failure.Kind != ErrorKind.Unavailable)
                {
                    return failure;
                }

                // Unknown outcome (timeout, connection failure, 5xx): the id was generated up front, so look it up.
                LogCreateOutcomeUnknown();
                var found = await LookUpAsync(tenantId, clientId, cancellationToken).ConfigureAwait(false);
                if (found is null)
                {
                    return Error.Unavailable(UnavailableCode, "The identity provider is unavailable.");
                }

                LogCreateRecovered();
                internalId = found;
            }
        }

        return await ReadSecretAsync(clientId, internalId, createdAt, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Result<IReadOnlyList<CredentialSummary>>> ListAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty)
        {
            return Error.Validation(InvalidRequestCode, "The credential request is not valid.");
        }

        var summaries = new List<CredentialSummary>();
        for (var first = 0; ; first += PageSize)
        {
            var path = $"{ClientsPath}?clientId={Uri.EscapeDataString(CredentialClientId.Prefix)}&search=true&first={first}&max={PageSize}";
            using var response = await TrySendAsync(
                "list", () => new HttpRequestMessage(HttpMethod.Get, path), cancellationToken).ConfigureAwait(false);

            if (response.Failure is not null || response.Response!.StatusCode != HttpStatusCode.OK)
            {
                return response.Failure ?? ErrorFor("list", response.Response!.StatusCode);
            }

            var page = await ReadJsonAsync(
                response.Response, KeycloakJsonContext.Default.ListKeycloakClientRepresentation, "list", cancellationToken)
                .ConfigureAwait(false);
            if (page is null)
            {
                return Error.Unexpected(UnexpectedCode, "The identity provider returned an unusable response.");
            }

            summaries.AddRange(page.Where(client => IsOwnedBy(client, tenantId)).Select(ToSummary));

            if (page.Count < PageSize)
            {
                return summaries;
            }
        }
    }

    public async Task<Result<RotatedCredential>> RotateAsync(Guid tenantId, string clientId, CancellationToken cancellationToken)
    {
        var owned = await ResolveOwnedAsync(tenantId, clientId, cancellationToken).ConfigureAwait(false);
        if (owned.IsFailure)
        {
            return owned.Error;
        }

        var path = $"{ClientsPath}/{Uri.EscapeDataString(owned.Value)}/client-secret";
        var rotatedAt = timeProvider.GetUtcNow();
        using var response = await TrySendAsync(
            "rotate", () => new HttpRequestMessage(HttpMethod.Post, path), cancellationToken).ConfigureAwait(false);

        if (response.Failure is not null || response.Response!.StatusCode != HttpStatusCode.OK)
        {
            return response.Failure ?? ErrorFor("rotate", response.Response!.StatusCode);
        }

        var secret = await ReadJsonAsync(
            response.Response, KeycloakJsonContext.Default.KeycloakSecretRepresentation, "rotate", cancellationToken)
            .ConfigureAwait(false);

        return string.IsNullOrEmpty(secret?.Value)
            ? Error.Unexpected(UnexpectedCode, "The identity provider returned an unusable response.")
            : new RotatedCredential(clientId, new ClientSecret(secret.Value), rotatedAt);
    }

    public async Task<Result> RevokeAsync(Guid tenantId, string clientId, CancellationToken cancellationToken)
    {
        var owned = await ResolveOwnedAsync(tenantId, clientId, cancellationToken).ConfigureAwait(false);
        if (owned.IsFailure)
        {
            return owned.Error;
        }

        var path = $"{ClientsPath}/{Uri.EscapeDataString(owned.Value)}";
        using var response = await TrySendAsync(
            "revoke", () => new HttpRequestMessage(HttpMethod.Delete, path), cancellationToken).ConfigureAwait(false);

        if (response.Failure is not null)
        {
            return response.Failure;
        }

        return response.Response!.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.OK
            ? Result.Success()
            : ErrorFor("revoke", response.Response.StatusCode);
    }

    /// <summary>
    /// Resolves the Keycloak internal id of a client the tenant owns (ADR-0011 A7). Anything else, whether it
    /// does not exist, belongs to another tenant or is a platform client, answers NotFound without telling which.
    /// Run before every mutating call.
    /// </summary>
    private async Task<Result<string>> ResolveOwnedAsync(Guid tenantId, string clientId, CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty)
        {
            return Error.Validation(InvalidRequestCode, "The credential request is not valid.");
        }

        var notFound = Error.NotFound(NotFoundCode, "The credential was not found.");
        if (!CredentialClientId.IsValid(clientId))
        {
            return notFound;
        }

        var path = $"{ClientsPath}?clientId={Uri.EscapeDataString(clientId)}";
        using var response = await TrySendAsync(
            "resolve", () => new HttpRequestMessage(HttpMethod.Get, path), cancellationToken).ConfigureAwait(false);

        if (response.Failure is not null || response.Response!.StatusCode != HttpStatusCode.OK)
        {
            return response.Failure ?? ErrorFor("resolve", response.Response!.StatusCode);
        }

        var clients = await ReadJsonAsync(
            response.Response, KeycloakJsonContext.Default.ListKeycloakClientRepresentation, "resolve", cancellationToken)
            .ConfigureAwait(false);
        if (clients is null)
        {
            return Error.Unexpected(UnexpectedCode, "The identity provider returned an unusable response.");
        }

        var id = clients.FirstOrDefault(client =>
            string.Equals(client.ClientId, clientId, StringComparison.Ordinal) && IsOwnedBy(client, tenantId))?.Id;
        return string.IsNullOrEmpty(id) ? notFound : id;
    }

    /// <summary>
    /// The ownership rule of ADR-0011 A7: the <c>cotejo-int-</c> prefix, <c>cotejo.managed = true</c>, and a
    /// hardcoded <c>tenant_id</c> mapper value equal to the caller's tenant (every such mapper must match).
    /// </summary>
    internal static bool IsOwnedBy(KeycloakClientRepresentation client, Guid tenantId)
    {
        if (client.ClientId is null || !client.ClientId.StartsWith(CredentialClientId.Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        if (client.Attributes is null
            || !client.Attributes.TryGetValue(ManagedAttribute, out var managed)
            || !string.Equals(managed, "true", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var tenantMappers = (client.ProtocolMappers ?? [])
            .Where(mapper => mapper.ProtocolMapper == HardcodedClaimMapper
                && mapper.Config is not null
                && mapper.Config.TryGetValue("claim.name", out var claim)
                && claim == TenantIdClaim)
            .ToList();

        return tenantMappers.Count > 0
            && tenantMappers.All(mapper =>
                mapper.Config!.TryGetValue("claim.value", out var value)
                && Guid.TryParse(value, out var mapped)
                && mapped == tenantId);
    }

    private static KeycloakClientRepresentation BuildRepresentation(
        Guid tenantId, string clientId, string label, DateTimeOffset createdAt) => new()
    {
        ClientId = clientId,
        Name = label.Trim(),
        Enabled = true,
        Protocol = "openid-connect",
        PublicClient = false,
        BearerOnly = false,
        ClientAuthenticatorType = "client-secret",
        StandardFlowEnabled = false,
        ImplicitFlowEnabled = false,
        DirectAccessGrantsEnabled = false,
        ServiceAccountsEnabled = true,
        FrontchannelLogout = false,
        FullScopeAllowed = false,
        Attributes = new Dictionary<string, string>
        {
            [ManagedAttribute] = "true",
            [CreatedAtAttribute] = createdAt.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
            [AccessTokenLifespanAttribute] = AccessTokenLifespanSeconds.ToString(CultureInfo.InvariantCulture),
        },
        DefaultClientScopes = ["basic"],
        ProtocolMappers =
        [
            HardcodedClaim(TenantIdClaim, tenantId.ToString("D", CultureInfo.InvariantCulture)),
            HardcodedClaim(PrincipalTypeClaim, ServicePrincipalType),
            new KeycloakProtocolMapperRepresentation
            {
                Name = $"audience {Audience}",
                Protocol = "openid-connect",
                ProtocolMapper = AudienceMapper,
                ConsentRequired = false,
                Config = new Dictionary<string, string>
                {
                    ["included.client.audience"] = Audience,
                    ["access.token.claim"] = "true",
                    ["id.token.claim"] = "false",
                    ["introspection.token.claim"] = "false",
                },
            },
            new KeycloakProtocolMapperRepresentation
            {
                Name = "role integration",
                Protocol = "openid-connect",
                ProtocolMapper = HardcodedRoleMapper,
                ConsentRequired = false,
                Config = new Dictionary<string, string> { ["role"] = IntegrationRole },
            },
        ],
    };

    private static KeycloakProtocolMapperRepresentation HardcodedClaim(string claim, string value) => new()
    {
        Name = claim,
        Protocol = "openid-connect",
        ProtocolMapper = HardcodedClaimMapper,
        ConsentRequired = false,
        Config = new Dictionary<string, string>
        {
            ["claim.name"] = claim,
            ["claim.value"] = value,
            ["jsonType.label"] = "String",
            ["access.token.claim"] = "true",
            ["id.token.claim"] = "false",
            ["userinfo.token.claim"] = "false",
            ["introspection.token.claim"] = "false",
            ["lightweight.claim"] = "false",
        },
    };

    private static CredentialSummary ToSummary(KeycloakClientRepresentation client)
    {
        DateTimeOffset? createdAt = null;
        if (client.Attributes is not null
            && client.Attributes.TryGetValue(CreatedAtAttribute, out var text)
            && DateTimeOffset.TryParse(
                text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
        {
            createdAt = parsed;
        }

        return new CredentialSummary(client.ClientId!, client.Name ?? string.Empty, createdAt);
    }

    private static string? LastSegment(Uri? location)
    {
        var text = location?.OriginalString.TrimEnd('/');
        var segment = text?[(text.LastIndexOf('/') + 1)..];
        return string.IsNullOrEmpty(segment) ? null : segment;
    }

    /// <summary>Looks the pre-generated client id up. <see langword="null"/> when absent, not owned, or the lookup failed.</summary>
    private async Task<string?> LookUpAsync(Guid tenantId, string clientId, CancellationToken cancellationToken)
    {
        var path = $"{ClientsPath}?clientId={Uri.EscapeDataString(clientId)}";
        using var response = await TrySendAsync(
            "lookup", () => new HttpRequestMessage(HttpMethod.Get, path), cancellationToken).ConfigureAwait(false);

        if (response.Failure is not null || response.Response!.StatusCode != HttpStatusCode.OK)
        {
            if (response.Failure is null)
            {
                _ = ErrorFor("lookup", response.Response!.StatusCode);
            }

            return null;
        }

        var clients = await ReadJsonAsync(
            response.Response, KeycloakJsonContext.Default.ListKeycloakClientRepresentation, "lookup", cancellationToken)
            .ConfigureAwait(false);

        return clients?.FirstOrDefault(client =>
            string.Equals(client.ClientId, clientId, StringComparison.Ordinal) && IsOwnedBy(client, tenantId))?.Id;
    }

    private async Task<Result<IssuedCredential>> ReadSecretAsync(
        string clientId, string internalId, DateTimeOffset createdAt, CancellationToken cancellationToken)
    {
        var path = $"{ClientsPath}/{Uri.EscapeDataString(internalId)}/client-secret";
        using var response = await TrySendAsync(
            "read-secret", () => new HttpRequestMessage(HttpMethod.Get, path), cancellationToken).ConfigureAwait(false);

        if (response.Failure is not null || response.Response!.StatusCode != HttpStatusCode.OK)
        {
            return response.Failure ?? ErrorFor("read-secret", response.Response!.StatusCode);
        }

        var secret = await ReadJsonAsync(
            response.Response, KeycloakJsonContext.Default.KeycloakSecretRepresentation, "read-secret", cancellationToken)
            .ConfigureAwait(false);

        return string.IsNullOrEmpty(secret?.Value)
            ? Error.Unexpected(UnexpectedCode, "The identity provider returned an unusable response.")
            : new IssuedCredential(clientId, new ClientSecret(secret.Value), createdAt);
    }

    private async Task<T?> ReadJsonAsync<T>(
        HttpResponseMessage response,
        System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo,
        string operation,
        CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            return await response.Content.ReadFromJsonAsync(typeInfo, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            LogUnexpectedStatus(operation, (int)response.StatusCode);
            return null;
        }
    }

    /// <summary>Sends one request; a transport failure comes back as <see cref="SendOutcome.Failure"/>, never as an exception.</summary>
    private async Task<SendOutcome> TrySendAsync(
        string operation, Func<HttpRequestMessage> build, CancellationToken cancellationToken)
    {
        using var request = build();
        try
        {
            var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            return new SendOutcome(response, null);
        }
        catch (HttpRequestException exception) when (exception.StatusCode is >= HttpStatusCode.BadRequest and < HttpStatusCode.InternalServerError)
        {
            // The provisioner token request was refused (e.g. a wrong secret): a misconfiguration, not an outage.
            LogTransportFailed(operation, nameof(HttpRequestException));
            return new SendOutcome(null, Error.Unexpected(UnexpectedCode, "The identity provider refused the provisioner credentials."));
        }
        catch (Exception exception) when (IsTransportFailure(exception, cancellationToken))
        {
            LogTransportFailed(operation, exception.GetType().Name);
            return new SendOutcome(null, Error.Unavailable(UnavailableCode, "The identity provider is unavailable."));
        }
    }

    private static bool IsTransportFailure(Exception exception, CancellationToken cancellationToken) => exception switch
    {
        HttpRequestException => true,
        ExecutionRejectedException => true,
        TimeoutException => true,
        OperationCanceledException => !cancellationToken.IsCancellationRequested,
        _ => false,
    };

    private Error ErrorFor(string operation, HttpStatusCode status)
    {
        LogUnexpectedStatus(operation, (int)status);
        return status switch
        {
            HttpStatusCode.NotFound => Error.NotFound(NotFoundCode, "The credential was not found."),
            HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError =>
                Error.Unavailable(UnavailableCode, "The identity provider is unavailable."),
            _ => Error.Unexpected(UnexpectedCode, "The identity provider returned an unexpected response."),
        };
    }

    [LoggerMessage(
        EventId = IdentityLogEvents.AdminApiTransportFailed,
        Level = LogLevel.Warning,
        Message = "Identity admin call {Operation} failed in transport ({ExceptionType}).")]
    private partial void LogTransportFailed(string operation, string exceptionType);

    [LoggerMessage(
        EventId = IdentityLogEvents.AdminApiUnexpectedStatus,
        Level = LogLevel.Warning,
        Message = "Identity admin call {Operation} returned status {StatusCode}.")]
    private partial void LogUnexpectedStatus(string operation, int statusCode);

    [LoggerMessage(
        EventId = IdentityLogEvents.CreateOutcomeUnknown,
        Level = LogLevel.Warning,
        Message = "The outcome of an API credential create is unknown; looking the client id up.")]
    private partial void LogCreateOutcomeUnknown();

    [LoggerMessage(
        EventId = IdentityLogEvents.CreateRecovered,
        Level = LogLevel.Information,
        Message = "An API credential create with an unknown outcome was found by its client id.")]
    private partial void LogCreateRecovered();

    private readonly record struct SendOutcome(HttpResponseMessage? Response, Error? Failure) : IDisposable
    {
        public void Dispose() => Response?.Dispose();
    }
}
