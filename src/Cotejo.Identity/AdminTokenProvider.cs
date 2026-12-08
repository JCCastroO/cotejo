using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Cotejo.Identity;

/// <summary>
/// Obtains the access token of one Admin API client (the provisioner or the onboarding client) by client credentials (ADR-0011 section 5) and caches it until
/// shortly before <c>exp</c> (ADR-0013 section 4). Concurrent callers share one token request. The token and
/// the client secret are never logged: failures log only the HTTP status code.
/// </summary>
internal sealed partial class AdminTokenProvider(
    AdminClientKind kind,
    IHttpClientFactory httpClientFactory,
    IOptions<IdentityOptions> options,
    TimeProvider timeProvider,
    ILogger<AdminTokenProvider> logger)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile CachedToken? _cached;

    public async ValueTask<string> GetTokenAsync(CancellationToken cancellationToken)
    {
        if (TryGetFresh() is { } cached)
        {
            return cached;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return TryGetFresh() ?? await RequestAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Drops <paramref name="staleToken"/> from the cache, e.g. after Keycloak answered 401 to it.</summary>
    public void Invalidate(string staleToken)
    {
        var current = _cached;
        if (current is not null && string.Equals(current.Value, staleToken, StringComparison.Ordinal))
        {
            Interlocked.CompareExchange(ref _cached, null, current);
        }
    }

    private string? TryGetFresh() =>
        _cached is { } current && timeProvider.GetUtcNow() < current.RefreshAt ? current.Value : null;

    private async Task<string> RequestAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var (clientId, secret) = kind == AdminClientKind.Onboarding
            ? (settings.OnboardingClientId, settings.OnboardingClientSecret)
            : (settings.ProvisionerClientId, settings.ProvisionerClientSecret);
        if (string.IsNullOrWhiteSpace(secret))
        {
            LogClientNotConfigured(kind.ToString());
            throw new HttpRequestException(
                "The identity provider client secret is not configured.", inner: null, HttpStatusCode.Unauthorized);
        }

        using var client = httpClientFactory.CreateClient(IdentityHttpClients.Token);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = clientId,
            ["client_secret"] = secret,
        });

        var path = $"realms/{Uri.EscapeDataString(settings.Realm)}/protocol/openid-connect/token";
        using var response = await client.PostAsync(path, form, cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            LogTokenRequestFailed(kind.ToString(), (int)response.StatusCode);
            throw new HttpRequestException(
                "The identity provider refused the Admin API token request.", inner: null, response.StatusCode);
        }

        TokenResponse? token = null;
        try
        {
            token = await response.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken).ConfigureAwait(false);
        }
        catch (System.Text.Json.JsonException)
        {
            // Handled below: the body is never logged, only the fact that it was unusable.
        }

        if (token is not { AccessToken.Length: > 0 })
        {
            LogTokenResponseInvalid(kind.ToString());
            throw new HttpRequestException(
                "The identity provider returned an unusable Admin API token response.",
                inner: null,
                HttpStatusCode.BadGateway);
        }

        var now = timeProvider.GetUtcNow();
        var lifetime = TimeSpan.FromSeconds(Math.Max(0, token.ExpiresIn - settings.TokenRefreshSkewSeconds));
        _cached = new CachedToken(token.AccessToken, now + lifetime);
        LogTokenAcquired(kind.ToString(), token.ExpiresIn);

        return token.AccessToken;
    }

    [LoggerMessage(
        EventId = IdentityLogEvents.AdminClientNotConfigured,
        Level = LogLevel.Warning,
        Message = "The identity provider client {Client} has no configured secret.")]
    private partial void LogClientNotConfigured(string client);

    [LoggerMessage(
        EventId = IdentityLogEvents.AdminTokenAcquired,
        Level = LogLevel.Debug,
        Message = "Admin API token acquired for client {Client}, valid for {ExpiresInSeconds} s.")]
    private partial void LogTokenAcquired(string client, int expiresInSeconds);

    [LoggerMessage(
        EventId = IdentityLogEvents.AdminTokenRequestFailed,
        Level = LogLevel.Warning,
        Message = "Admin API token request for client {Client} failed with status {StatusCode}.")]
    private partial void LogTokenRequestFailed(string client, int statusCode);

    [LoggerMessage(
        EventId = IdentityLogEvents.AdminTokenResponseInvalid,
        Level = LogLevel.Warning,
        Message = "Admin API token response for client {Client} was not usable.")]
    private partial void LogTokenResponseInvalid(string client);

    private sealed record CachedToken(string Value, DateTimeOffset RefreshAt);

    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string? AccessToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn);
}
