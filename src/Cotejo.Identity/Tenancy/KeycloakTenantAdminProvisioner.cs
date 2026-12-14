using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Cotejo.Application.Tenancy.Onboarding;
using Cotejo.Domain.Results;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly;

namespace Cotejo.Identity.Tenancy;

/// <summary>
/// Keycloak Admin REST API implementation of <see cref="ITenantAdminProvisioner"/> (ADR-0014 sections 5 to 7), over
/// a typed <see cref="HttpClient"/> that calls as the <c>cotejo-onboarding</c> client (user management only). The
/// pipeline never retries POST, PUT or DELETE. The adapter:
/// <list type="bullet">
/// <item>changes (assigns a role to, invites, deletes) only users that carry the request's <c>cotejo.onboarding_id</c>;</item>
/// <item>never changes an existing user's <c>tenant_id</c>, and writes it only when it creates the user;</item>
/// <item>assigns no role other than <c>cotejo-api.tenant-admin</c>.</item>
/// </list>
/// No e-mail, name, user id, password or response body is ever logged or put in an error message.
/// </summary>
internal sealed partial class KeycloakTenantAdminProvisioner(
    HttpClient httpClient,
    IOptions<IdentityOptions> options,
    IOptions<OnboardingOptions> onboardingOptions,
    ILogger<KeycloakTenantAdminProvisioner> logger) : ITenantAdminProvisioner
{
    internal const string TenantIdAttribute = "tenant_id";
    internal const string OnboardingIdAttribute = "cotejo.onboarding_id";
    internal const string UpdatePasswordAction = "UPDATE_PASSWORD";
    internal const string VerifyEmailAction = "VERIFY_EMAIL";
    internal const string RoleClientId = "cotejo-api";
    internal const string TenantAdminRole = "tenant-admin";

    internal const string UnavailableCode = "identity.unavailable";
    internal const string UnexpectedCode = "identity.unexpected_response";
    internal const string InvalidRequestCode = "onboarding.invalid_request";
    internal const string NotFoundCode = "onboarding.admin_not_found";
    internal const string RoleMissingCode = "onboarding.admin_role_missing";

    private const int AvailableRolesPageSize = 50;

    private string RealmPath => $"admin/realms/{Uri.EscapeDataString(options.Value.Realm)}";

    private string UsersPath => $"{RealmPath}/users";

    public async Task<Result<TenantAdminUser>> CreateOrAdoptAsync(TenantAdminRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.TenantId == Guid.Empty
            || request.OnboardingId == Guid.Empty
            || string.IsNullOrWhiteSpace(request.Email)
            || !request.Email.Contains('@', StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(request.FirstName)
            || string.IsNullOrWhiteSpace(request.LastName))
        {
            return Error.Validation(InvalidRequestCode, "The tenant admin request is not valid.");
        }

        var email = request.Email.Trim().ToLowerInvariant();
        var representation = new KeycloakUserRepresentation
        {
            Username = email,
            Email = email,
            FirstName = request.FirstName.Trim(),
            LastName = request.LastName.Trim(),
            Enabled = true,
            EmailVerified = false,
            RequiredActions = [UpdatePasswordAction, VerifyEmailAction],
            Attributes = new Dictionary<string, List<string>>
            {
                [TenantIdAttribute] = [request.TenantId.ToString("D", CultureInfo.InvariantCulture)],
                [OnboardingIdAttribute] = [request.OnboardingId.ToString("D", CultureInfo.InvariantCulture)],
            },
        };

        using var response = await TrySendAsync(
            "create-user",
            () => new HttpRequestMessage(HttpMethod.Post, UsersPath)
            {
                Content = JsonContent.Create(representation, KeycloakUserJsonContext.Default.KeycloakUserRepresentation),
            },
            cancellationToken).ConfigureAwait(false);

        if (response.Response?.StatusCode == HttpStatusCode.Created)
        {
            var located = LastSegment(response.Response.Headers.Location);
            if (located is not null)
            {
                return new TenantAdminUser(located, request.TenantId, request.OnboardingId);
            }

            // No Location header: the user exists, so the lookup finds it.
            return await FindOwnAsync(email, request, unknownOutcome: false, cancellationToken).ConfigureAwait(false);
        }

        if (response.Response?.StatusCode == HttpStatusCode.Conflict)
        {
            return await FindOwnAsync(email, request, unknownOutcome: false, cancellationToken).ConfigureAwait(false);
        }

        var failure = response.Failure ?? ErrorFor("create-user", response.Response!.StatusCode);
        if (failure.Kind != ErrorKind.Unavailable)
        {
            return failure;
        }

        // Unknown outcome (timeout, connection failure, 5xx): the onboarding id is on the user if it was created.
        LogCreateOutcomeUnknown();
        return await FindOwnAsync(email, request, unknownOutcome: true, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Result> AssignTenantAdminRoleAsync(string userId, Guid onboardingId, CancellationToken cancellationToken)
    {
        var guard = await GuardOwnedAsync(userId, onboardingId, "assign-role-guard", cancellationToken).ConfigureAwait(false);
        if (guard.IsFailure)
        {
            return guard.Error;
        }

        var user = Uri.EscapeDataString(userId);

        // Already assigned: nothing to write (a repeat has no further effect).
        using (var mappings = await TrySendAsync(
            "read-role-mappings",
            () => new HttpRequestMessage(HttpMethod.Get, $"{UsersPath}/{user}/role-mappings"),
            cancellationToken).ConfigureAwait(false))
        {
            if (mappings.Failure is not null || mappings.Response!.StatusCode != HttpStatusCode.OK)
            {
                return mappings.Failure ?? ErrorFor("read-role-mappings", mappings.Response!.StatusCode);
            }

            var current = await ReadJsonAsync(
                mappings.Response, KeycloakUserJsonContext.Default.KeycloakRoleMappingsRepresentation, "read-role-mappings", cancellationToken)
                .ConfigureAwait(false);
            if (current is null)
            {
                return Error.Unexpected(UnexpectedCode, "The identity provider returned an unusable response.");
            }

            if (current.ClientMappings is not null
                && current.ClientMappings.TryGetValue(RoleClientId, out var own)
                && own.Mappings is not null
                && own.Mappings.Any(role => string.Equals(role.Name, TenantAdminRole, StringComparison.Ordinal)))
            {
                return Result.Success();
            }
        }

        // The onboarding client may not read clients (ADR-0014 section 6), so the role id and the client's internal
        // id come from the roles still available to this user, which needs only user-management rights.
        var available = await FindAvailableRoleAsync(user, cancellationToken).ConfigureAwait(false);
        if (available.IsFailure)
        {
            return available.Error;
        }

        var role = new KeycloakRoleRepresentation { Id = available.Value.Id, Name = TenantAdminRole };
        var path = $"{UsersPath}/{user}/role-mappings/clients/{Uri.EscapeDataString(available.Value.ClientId!)}";
        using var assign = await TrySendAsync(
            "assign-role",
            () => new HttpRequestMessage(HttpMethod.Post, path)
            {
                Content = JsonContent.Create([role], KeycloakUserJsonContext.Default.ListKeycloakRoleRepresentation),
            },
            cancellationToken).ConfigureAwait(false);

        return assign.Failure is null && assign.Response!.StatusCode == HttpStatusCode.NoContent
            ? Result.Success()
            : assign.Failure ?? ErrorFor("assign-role", assign.Response!.StatusCode);
    }

    public async Task<Result> SendInviteAsync(string userId, Guid onboardingId, CancellationToken cancellationToken)
    {
        var guard = await GuardOwnedAsync(userId, onboardingId, "invite-guard", cancellationToken).ConfigureAwait(false);
        if (guard.IsFailure)
        {
            return guard.Error;
        }

        var lifespan = (int)Math.Ceiling(onboardingOptions.Value.InviteLinkLifetime.TotalSeconds);
        var path = $"{UsersPath}/{Uri.EscapeDataString(userId)}/execute-actions-email?lifespan={lifespan.ToString(CultureInfo.InvariantCulture)}";
        using var response = await TrySendAsync(
            "send-invite",
            () => new HttpRequestMessage(HttpMethod.Put, path)
            {
                Content = JsonContent.Create(
                    new List<string> { UpdatePasswordAction, VerifyEmailAction }, KeycloakUserJsonContext.Default.ListString),
            },
            cancellationToken).ConfigureAwait(false);

        return response.Failure is null && response.Response!.StatusCode == HttpStatusCode.NoContent
            ? Result.Success()
            : response.Failure ?? ErrorFor("send-invite", response.Response!.StatusCode);
    }

    public async Task<Result<TenantAdminUser>> GetAsync(string userId, CancellationToken cancellationToken)
    {
        var user = await ReadUserAsync(userId, "get-user", cancellationToken).ConfigureAwait(false);
        return user.IsFailure ? user.Error : ToUser(user.Value);
    }

    public async Task<Result> DeleteAsync(string userId, Guid onboardingId, CancellationToken cancellationToken)
    {
        var guard = await GuardOwnedAsync(userId, onboardingId, "delete-guard", cancellationToken).ConfigureAwait(false);
        if (guard.IsFailure)
        {
            return guard.Error;
        }

        using var response = await TrySendAsync(
            "delete-user",
            () => new HttpRequestMessage(HttpMethod.Delete, $"{UsersPath}/{Uri.EscapeDataString(userId)}"),
            cancellationToken).ConfigureAwait(false);

        return response.Failure is null && response.Response!.StatusCode == HttpStatusCode.NoContent
            ? Result.Success()
            : response.Failure ?? ErrorFor("delete-user", response.Response!.StatusCode);
    }

    private static TenantAdminUser ToUser(KeycloakUserRepresentation user) =>
        new(user.Id!, GuidAttribute(user, TenantIdAttribute), GuidAttribute(user, OnboardingIdAttribute), user.EmailVerified == true);

    private static Guid? GuidAttribute(KeycloakUserRepresentation user, string name) =>
        user.Attributes is not null
        && user.Attributes.TryGetValue(name, out var values)
        && values is { Count: 1 }
        && Guid.TryParse(values[0], out var parsed)
            ? parsed
            : null;

    private static string? LastSegment(Uri? location)
    {
        var text = location?.OriginalString.TrimEnd('/');
        var segment = text?[(text.LastIndexOf('/') + 1)..];
        return string.IsNullOrEmpty(segment) ? null : segment;
    }

    /// <summary>
    /// After a 409 or an unknown create outcome: the user holding the e-mail is ours only when both
    /// <c>cotejo.onboarding_id</c> and <c>tenant_id</c> match the request. Otherwise the e-mail is taken (409), or,
    /// for an unknown outcome with no such user, the identity provider is unavailable.
    /// </summary>
    private async Task<Result<TenantAdminUser>> FindOwnAsync(
        string email, TenantAdminRequest request, bool unknownOutcome, CancellationToken cancellationToken)
    {
        foreach (var query in new[] { "username", "email" })
        {
            var path = $"{UsersPath}?{query}={Uri.EscapeDataString(email)}&exact=true&briefRepresentation=false";
            using var response = await TrySendAsync(
                "lookup-user", () => new HttpRequestMessage(HttpMethod.Get, path), cancellationToken).ConfigureAwait(false);

            if (response.Failure is not null || response.Response!.StatusCode != HttpStatusCode.OK)
            {
                return response.Failure ?? ErrorFor("lookup-user", response.Response!.StatusCode);
            }

            var users = await ReadJsonAsync(
                response.Response, KeycloakUserJsonContext.Default.ListKeycloakUserRepresentation, "lookup-user", cancellationToken)
                .ConfigureAwait(false);
            if (users is null)
            {
                return Error.Unexpected(UnexpectedCode, "The identity provider returned an unusable response.");
            }

            var found = users.FirstOrDefault(user => !string.IsNullOrEmpty(user.Id)
                && (string.Equals(user.Email, email, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(user.Username, email, StringComparison.OrdinalIgnoreCase)));
            if (found is null)
            {
                continue;
            }

            var candidate = ToUser(found);
            if (candidate.OnboardingId == request.OnboardingId && candidate.TenantId == request.TenantId)
            {
                if (unknownOutcome)
                {
                    LogCreateRecovered();
                }
                else
                {
                    LogAdopted();
                }

                return candidate;
            }

            return EmailTaken();
        }

        return unknownOutcome
            ? Error.Unavailable(UnavailableCode, "The identity provider is unavailable.")
            : EmailTaken();
    }

    private static Error EmailTaken() =>
        Error.Conflict(ITenantAdminProvisioner.AdminEmailTakenCode, "The admin e-mail is already in use.");

    private async Task<Result<KeycloakUserRepresentation>> ReadUserAsync(
        string userId, string operation, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(userId, out _))
        {
            return Error.NotFound(NotFoundCode, "The tenant admin was not found.");
        }

        var path = $"{UsersPath}/{Uri.EscapeDataString(userId)}";
        using var response = await TrySendAsync(
            operation, () => new HttpRequestMessage(HttpMethod.Get, path), cancellationToken).ConfigureAwait(false);

        if (response.Failure is not null || response.Response!.StatusCode != HttpStatusCode.OK)
        {
            return response.Failure ?? ErrorFor(operation, response.Response!.StatusCode);
        }

        var user = await ReadJsonAsync(
            response.Response, KeycloakUserJsonContext.Default.KeycloakUserRepresentation, operation, cancellationToken)
            .ConfigureAwait(false);

        return string.IsNullOrEmpty(user?.Id)
            ? Error.Unexpected(UnexpectedCode, "The identity provider returned an unusable response.")
            : user;
    }

    /// <summary>The user must exist and carry this onboarding's id; anything else is reported as not found.</summary>
    private async Task<Result> GuardOwnedAsync(
        string userId, Guid onboardingId, string operation, CancellationToken cancellationToken)
    {
        if (onboardingId == Guid.Empty)
        {
            return Error.Validation(InvalidRequestCode, "The tenant admin request is not valid.");
        }

        var user = await ReadUserAsync(userId, operation, cancellationToken).ConfigureAwait(false);
        if (user.IsFailure)
        {
            return user.Error;
        }

        return GuidAttribute(user.Value, OnboardingIdAttribute) == onboardingId
            ? Result.Success()
            : Error.NotFound(NotFoundCode, "The tenant admin was not found.");
    }

    private async Task<Result<KeycloakAvailableRoleRepresentation>> FindAvailableRoleAsync(
        string escapedUserId, CancellationToken cancellationToken)
    {
        var path = $"{RealmPath}/ui-ext/available-roles/users/{escapedUserId}?first=0&max={AvailableRolesPageSize}&search={TenantAdminRole}";
        using var response = await TrySendAsync(
            "find-role", () => new HttpRequestMessage(HttpMethod.Get, path), cancellationToken).ConfigureAwait(false);

        if (response.Failure is not null || response.Response!.StatusCode != HttpStatusCode.OK)
        {
            return response.Failure ?? ErrorFor("find-role", response.Response!.StatusCode);
        }

        var roles = await ReadJsonAsync(
            response.Response, KeycloakUserJsonContext.Default.ListKeycloakAvailableRoleRepresentation, "find-role", cancellationToken)
            .ConfigureAwait(false);

        var role = roles?.FirstOrDefault(item =>
            string.Equals(item.Client, RoleClientId, StringComparison.Ordinal)
            && string.Equals(item.Role, TenantAdminRole, StringComparison.Ordinal)
            && !string.IsNullOrEmpty(item.Id)
            && !string.IsNullOrEmpty(item.ClientId));

        return role is null
            ? Error.Unexpected(RoleMissingCode, "The tenant-admin role is not available in the identity provider.")
            : role;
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
            // The onboarding token request was refused (e.g. a wrong or missing secret): a misconfiguration, not an outage.
            LogTransportFailed(operation, nameof(HttpRequestException));
            return new SendOutcome(null, Error.Unexpected(UnexpectedCode, "The identity provider refused the onboarding credentials."));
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
            HttpStatusCode.NotFound => Error.NotFound(NotFoundCode, "The tenant admin was not found."),
            HttpStatusCode.BadRequest => Error.Validation(InvalidRequestCode, "The tenant admin request is not valid."),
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
        EventId = IdentityLogEvents.AdminCreateOutcomeUnknown,
        Level = LogLevel.Warning,
        Message = "The outcome of a tenant admin create is unknown; looking the user up.")]
    private partial void LogCreateOutcomeUnknown();

    [LoggerMessage(
        EventId = IdentityLogEvents.AdminCreateRecovered,
        Level = LogLevel.Information,
        Message = "A tenant admin create with an unknown outcome was found by its onboarding id.")]
    private partial void LogCreateRecovered();

    [LoggerMessage(
        EventId = IdentityLogEvents.AdminAdopted,
        Level = LogLevel.Information,
        Message = "An earlier attempt of the same onboarding had created the tenant admin; adopted it.")]
    private partial void LogAdopted();

    private readonly record struct SendOutcome(HttpResponseMessage? Response, Error? Failure) : IDisposable
    {
        public void Dispose() => Response?.Dispose();
    }
}
