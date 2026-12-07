using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;

namespace Cotejo.Identity.UnitTests;

/// <summary>ADR-0013 section 4: unsafe methods are never retried; attempt timeout 10 s, total timeout 30 s.</summary>
public class ResilienceTests
{
    private static HttpResponseMessage Unavailable(HttpRequestMessage _) => new(HttpStatusCode.ServiceUnavailable);

    private static void NoRetryDelay(IServiceCollection services) =>
        services.AddOptions<HttpStandardResilienceOptions>($"{IdentityHttpClients.AdminApi}-standard")
            .Configure(options =>
            {
                options.Retry.Delay = TimeSpan.Zero;
                options.Retry.BackoffType = Polly.DelayBackoffType.Constant;
                options.Retry.UseJitter = false;
            });

    public static TheoryData<string> UnsafeMethods => new("POST", "PUT", "DELETE");

    [Theory]
    [MemberData(nameof(UnsafeMethods))]
    public async Task Unsafe_methods_are_never_retried_on_a_503(string method)
    {
        using var harness = new IdentityHarness(Unavailable, NoRetryDelay);
        var http = new HttpMethod(method);

        using var response = await harness.AdminClient.SendAsync(
            new HttpRequestMessage(http, "/admin/realms/cotejo/clients") { Content = new StringContent("{}") });

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        harness.Handler.AdminCalls(http).Should().Be(1, "{0} must be sent exactly once", method);
    }

    [Fact]
    public async Task Post_is_never_retried_even_when_the_defaults_are_registered_after_AddIdentity()
    {
        using var harness = new IdentityHarness(Unavailable, NoRetryDelay, defaultsAfterIdentity: true);

        using var response = await harness.AdminClient.PostAsync("/admin/realms/cotejo/clients", new StringContent("{}"));

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        harness.Handler.AdminCalls(HttpMethod.Post).Should().Be(1);
    }

    [Fact]
    public async Task Unsafe_methods_are_never_retried_after_a_connection_failure()
    {
        using var harness = new IdentityHarness(_ => throw new HttpRequestException("connection reset"), NoRetryDelay);

        var act = () => harness.AdminClient.PostAsync("/admin/realms/cotejo/clients", new StringContent("{}"));

        await act.Should().ThrowAsync<HttpRequestException>();
        harness.Handler.AdminCalls(HttpMethod.Post).Should().Be(1);
    }

    [Fact]
    public async Task Get_is_still_retried_by_the_standard_handler()
    {
        using var harness = new IdentityHarness(Unavailable, NoRetryDelay);

        using var response = await harness.AdminClient.GetAsync("/admin/realms/cotejo/clients");

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        harness.Handler.AdminCalls(HttpMethod.Get).Should().BeGreaterThan(1);
    }

    [Theory]
    [InlineData(IdentityHttpClients.AdminApi)]
    [InlineData(IdentityHttpClients.Token)]
    public void Attempt_timeout_is_10_seconds_and_total_timeout_is_30_seconds(string client)
    {
        using var harness = new IdentityHarness();

        var options = harness.Services.GetRequiredService<IOptionsMonitor<HttpStandardResilienceOptions>>()
            .Get($"{client}-standard");

        options.AttemptTimeout.Timeout.Should().Be(TimeSpan.FromSeconds(10));
        options.TotalRequestTimeout.Timeout.Should().Be(TimeSpan.FromSeconds(30));
    }
}
