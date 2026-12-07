using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Cotejo.Identity;

/// <summary>
/// Obtains the provisioner access token by client credentials (ADR-0011 section 5) and caches it until
/// shortly before <c>exp</c> (ADR-0013 section 4). Concurrent callers share one token request. The token and
/// the client secret are never logged: failures log only the HTTP status code.
/// </summary>
internal sealed partial class ProvisionerTokenProvider(
    IHttpClientFactory httpClientFactory,
    IOptions<IdentityOptions> options,
    TimeProvider timeProvider,
    ILogger<ProvisionerTokenProvider> logger)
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
        using var client = httpClientFactory.CreateClient(IdentityHttpClients.Token);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = settings.ProvisionerClientId,
            ["client_secret"] = settings.ProvisionerClientSecret!,
        });

        var path = $"realms/{Uri.EscapeDataString(settings.Realm)}/protocol/openid-connect/token";
        using var response = await client.PostAsync(path, form, cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            LogTokenRequestFailed((int)response.StatusCode);
            throw new HttpRequestException(
                "The identity provider refused the provisioner token request.", inner: null, response.StatusCode);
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
            LogTokenResponseInvalid();
            throw new HttpRequestException(
                "The identity provider returned an unusable provisioner token response.",
                inner: null,
                HttpStatusCode.BadGateway);
        }

        var now = timeProvider.GetUtcNow();
        var lifetime = TimeSpan.FromSeconds(Math.Max(0, token.ExpiresIn - settings.TokenRefreshSkewSeconds));
        _cached = new CachedToken(token.AccessToken, now + lifetime);
        LogTokenAcquired(token.ExpiresIn);

        return token.AccessToken;
    }

    [LoggerMessage(
        EventId = IdentityLogEvents.ProvisionerTokenAcquired,
        Level = LogLevel.Debug,
        Message = "Provisioner token acquired, valid for {ExpiresInSeconds} s.")]
    private partial void LogTokenAcquired(int expiresInSeconds);

    [LoggerMessage(
        EventId = IdentityLogEvents.ProvisionerTokenRequestFailed,
        Level = LogLevel.Warning,
        Message = "Provisioner token request failed with status {StatusCode}.")]
    private partial void LogTokenRequestFailed(int statusCode);

    [LoggerMessage(
        EventId = IdentityLogEvents.ProvisionerTokenResponseInvalid,
        Level = LogLevel.Warning,
        Message = "Provisioner token response was not usable.")]
    private partial void LogTokenResponseInvalid();

    private sealed record CachedToken(string Value, DateTimeOffset RefreshAt);

    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string? AccessToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn);
}
