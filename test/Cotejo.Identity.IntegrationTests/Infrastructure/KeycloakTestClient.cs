using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cotejo.Application.Tenancy;
using Cotejo.Application.Tenancy.Onboarding;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Cotejo.Identity.IntegrationTests.Infrastructure;

/// <summary>Raw Keycloak access for the tests, independent of the code under test.</summary>
internal sealed class KeycloakTestClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly IHost _host;

    public KeycloakTestClient(KeycloakFixture keycloak)
    {
        _http = new HttpClient { BaseAddress = keycloak.BaseAddress };

        // Composed exactly as the Api does it: builder.AddIdentity().
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Identity:BaseAddress"] = keycloak.BaseAddress.ToString(),
            ["Identity:ProvisionerClientSecret"] = KeycloakFixture.ProvisionerSecret,
            ["Identity:OnboardingClientSecret"] = KeycloakFixture.OnboardingSecret,
        });
        builder.AddIdentity();
        _host = builder.Build();
    }

    public ITenantClientManager Manager => _host.Services.GetRequiredService<ITenantClientManager>();

    public ITenantAdminProvisioner Provisioner => _host.Services.GetRequiredService<ITenantAdminProvisioner>();

    public async Task<string> TokenAsync(string clientId, string secret)
    {
        using var response = await _http.PostAsync(
            "realms/cotejo/protocol/openid-connect/token",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = clientId,
                ["client_secret"] = secret,
            }));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!["access_token"]!.GetValue<string>();
    }

    /// <summary>A client_credentials request that may fail: the status and the OAuth <c>error</c> code, if any.</summary>
    public async Task<(HttpStatusCode Status, string? Error)> TokenStatusAsync(string clientId, string secret)
    {
        using var response = await _http.PostAsync(
            "realms/cotejo/protocol/openid-connect/token",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = clientId,
                ["client_secret"] = secret,
            }));
        if (response.IsSuccessStatusCode)
        {
            return (response.StatusCode, null);
        }

        var body = await response.Content.ReadFromJsonAsync<JsonObject>();
        return (response.StatusCode, body?["error"]?.GetValue<string>());
    }

    public async Task<HttpResponseMessage> AdminAsync(HttpMethod method, string path, string token, JsonNode? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            request.Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
        }

        return await _http.SendAsync(request);
    }

    public async Task<string> ProvisionerTokenAsync() =>
        await TokenAsync("cotejo-provisioner", KeycloakFixture.ProvisionerSecret);

    /// <summary>The full client representation read back with the provisioner token.</summary>
    public async Task<JsonObject?> FindClientAsync(string clientId)
    {
        var token = await ProvisionerTokenAsync();
        using var response = await AdminAsync(HttpMethod.Get, $"admin/realms/cotejo/clients?clientId={clientId}", token);
        response.EnsureSuccessStatusCode();
        var list = (await response.Content.ReadFromJsonAsync<JsonArray>())!;
        return list.Count == 0 ? null : list[0]!.AsObject();
    }

    public static JsonObject ClaimsOf(string jwt)
    {
        var payload = jwt.Split('.')[1].Replace('-', '+').Replace('_', '/');
        payload = payload.PadRight(payload.Length + ((4 - (payload.Length % 4)) % 4), '=');
        return JsonNode.Parse(Convert.FromBase64String(payload))!.AsObject();
    }

    public void Dispose()
    {
        _http.Dispose();
        _host.Dispose();
    }
}
