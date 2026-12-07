using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Cotejo.Identity.UnitTests;

/// <summary>The provisioner-token handler: client credentials, cached, refreshed before expiry.</summary>
public class ProvisionerTokenTests
{
    [Fact]
    public async Task Admin_requests_carry_the_provisioner_bearer_token()
    {
        using var harness = new IdentityHarness();

        using var response = await harness.AdminClient.GetAsync("/admin/realms/cotejo/clients");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        harness.Handler.Calls.Should().Contain(call =>
            call.Path == "/admin/realms/cotejo/clients" && call.Authorization == $"Bearer {IdentityHarness.Token}");
    }

    [Fact]
    public async Task Token_request_uses_the_provisioner_client_credentials_grant()
    {
        string? form = null;
        using var harness = new IdentityHarness();
        harness.Handler.OnToken = request => form = request.Content!.ReadAsStringAsync().Result;

        await harness.AdminClient.GetAsync("/admin/realms/cotejo/clients");

        harness.Handler.Calls.Should().Contain(call => call.Path == "/realms/cotejo/protocol/openid-connect/token");
        form.Should().Contain("grant_type=client_credentials")
            .And.Contain("client_id=cotejo-provisioner")
            .And.Contain($"client_secret={IdentityHarness.Secret}");
    }

    [Fact]
    public async Task Token_is_cached_between_requests()
    {
        using var harness = new IdentityHarness();

        await harness.AdminClient.GetAsync("/admin/realms/cotejo/clients");
        await harness.AdminClient.GetAsync("/admin/realms/cotejo/clients");
        await harness.AdminClient.DeleteAsync("/admin/realms/cotejo/clients/x");

        harness.Handler.TokenCalls.Should().Be(1);
    }

    [Fact]
    public async Task Token_is_refreshed_shortly_before_it_expires()
    {
        using var harness = new IdentityHarness();

        await harness.AdminClient.GetAsync("/admin/realms/cotejo/clients");
        harness.Time.Advance(TimeSpan.FromSeconds(269));
        await harness.AdminClient.GetAsync("/admin/realms/cotejo/clients");
        harness.Handler.TokenCalls.Should().Be(1, "30 s of skew leave the token valid until 270 s");

        harness.Time.Advance(TimeSpan.FromSeconds(2));
        await harness.AdminClient.GetAsync("/admin/realms/cotejo/clients");

        harness.Handler.TokenCalls.Should().Be(2);
    }

    [Fact]
    public async Task Token_is_dropped_when_keycloak_answers_401_so_the_next_request_fetches_a_new_one()
    {
        using var harness = new IdentityHarness(request =>
            new HttpResponseMessage(request.Method == HttpMethod.Delete ? HttpStatusCode.Unauthorized : HttpStatusCode.OK));

        await harness.AdminClient.DeleteAsync("/admin/realms/cotejo/clients/x");
        await harness.AdminClient.GetAsync("/admin/realms/cotejo/clients");

        harness.Handler.TokenCalls.Should().Be(2);
    }

    [Fact]
    public async Task Concurrent_requests_share_one_token_request()
    {
        using var harness = new IdentityHarness();

        await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(_ => harness.AdminClient.GetAsync("/admin/realms/cotejo/clients")));

        harness.Handler.TokenCalls.Should().Be(1);
    }

    [Fact]
    public async Task A_refused_token_request_surfaces_as_HttpRequestException_without_calling_the_admin_api()
    {
        using var harness = new IdentityHarness();
        harness.Handler.TokenStatus = 401;

        var act = () => harness.AdminClient.PostAsync("/admin/realms/cotejo/clients", new StringContent("{}"));

        var failure = await act.Should().ThrowAsync<HttpRequestException>();
        failure.Which.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        failure.Which.Message.Should().NotContain(IdentityHarness.Secret);
        harness.Handler.AdminCalls(HttpMethod.Post).Should().Be(0);
    }

    [Fact]
    public void Options_without_a_secret_or_base_address_fail_validation()
    {
        var validator = new IdentityOptionsValidator();

        var result = validator.Validate(null, new IdentityOptions());

        result.Failed.Should().BeTrue();
        result.Failures.Should().Contain(failure => failure.Contains("ProvisionerClientSecret"))
            .And.Contain(failure => failure.Contains("BaseAddress"));
    }

    [Fact]
    public void Defaults_target_the_cotejo_realm_and_the_provisioner_client()
    {
        using var harness = new IdentityHarness();

        var options = harness.Services.GetRequiredService<IOptions<IdentityOptions>>().Value;

        options.Realm.Should().Be("cotejo");
        options.ProvisionerClientId.Should().Be("cotejo-provisioner");
    }
}
