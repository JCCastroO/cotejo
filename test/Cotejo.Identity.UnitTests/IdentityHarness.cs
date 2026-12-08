using System.Net;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;

namespace Cotejo.Identity.UnitTests;

/// <summary>
/// Builds the Identity registration the way the Api does: the ServiceDefaults standard resilience handler is
/// applied to every client with <c>ConfigureHttpClientDefaults</c>, then <c>AddIdentity</c> runs. The network is a
/// scripted <see cref="StubHandler"/>.
/// </summary>
internal sealed class IdentityHarness : IDisposable
{
    public const string Secret = "PLANTED-SECRET-provisioner-7f3a";
    public const string Token = "PLANTED-TOKEN-eyJhbGciOi-9c1d";
    public const string OnboardingSecret = "PLANTED-SECRET-onboarding-2b8e";

    private readonly ServiceProvider _provider;

    public IdentityHarness(Func<HttpRequestMessage, HttpResponseMessage>? admin = null, Action<IServiceCollection>? extra = null, bool defaultsAfterIdentity = false, string inviteLifetime = "3.00:00:00")
    {
        Handler = new StubHandler(admin ?? (_ => new HttpResponseMessage(HttpStatusCode.OK)));

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Identity:BaseAddress"] = "http://keycloak.test",
            ["Identity:ProvisionerClientSecret"] = Secret,
            ["Identity:OnboardingClientSecret"] = OnboardingSecret,
            ["Onboarding:InviteLinkLifetime"] = inviteLifetime,
        }).Build();

        var services = new ServiceCollection();
        services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddFakeLogging().RestrictHttpClientLogging(isDevelopment: true));
        if (!defaultsAfterIdentity)
        {
            services.ConfigureHttpClientDefaults(http => http.AddStandardResilienceHandler());
        }

        services.AddIdentity(configuration);
        if (defaultsAfterIdentity)
        {
            services.ConfigureHttpClientDefaults(http => http.AddStandardResilienceHandler());
        }

        services.AddSingleton<TimeProvider>(Time);
        services.AddHttpClient(IdentityHttpClients.AdminApi).ConfigurePrimaryHttpMessageHandler(() => Handler);
        services.AddHttpClient(IdentityHttpClients.OnboardingAdminApi).ConfigurePrimaryHttpMessageHandler(() => Handler);
        services.AddHttpClient(IdentityHttpClients.Token).ConfigurePrimaryHttpMessageHandler(() => Handler);
        foreach (var client in new[] { IdentityHttpClients.AdminApi, IdentityHttpClients.OnboardingAdminApi, IdentityHttpClients.Token })
        {
            services.AddOptions<HttpStandardResilienceOptions>($"{client}-standard").Configure(options =>
            {
                options.Retry.Delay = TimeSpan.Zero;
                options.Retry.BackoffType = Polly.DelayBackoffType.Constant;
                options.Retry.UseJitter = false;
            });
        }

        extra?.Invoke(services);

        _provider = services.BuildServiceProvider();
    }

    public StubHandler Handler { get; }

    public FakeLogCollector Logs => _provider.GetFakeLogCollector();

    public ManualTimeProvider Time { get; } = new(DateTimeOffset.Parse("2026-12-07T12:00:00Z"));

    public IServiceProvider Services => _provider;

    public HttpClient AdminClient => _provider.GetRequiredService<IHttpClientFactory>().CreateClient(IdentityHttpClients.AdminApi);

    public void Dispose() => _provider.Dispose();
}

internal sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> admin) : HttpMessageHandler
{
    private readonly List<(HttpMethod Method, string Path, string? Authorization)> _calls = [];

    public int TokenStatus { get; set; } = 200;

    public int ExpiresIn { get; set; } = 300;

    public Action<HttpRequestMessage>? OnToken { get; set; }

    /// <summary>The form bodies of the token requests, in order.</summary>
    public List<string> TokenForms { get; } = [];

    public string TokenBody { get; set; } = string.Empty;

    public IReadOnlyList<(HttpMethod Method, string Path, string? Authorization)> Calls
    {
        get { lock (_calls) { return [.. _calls]; } }
    }

    public int TokenCalls => Calls.Count(call => call.Path.EndsWith("/protocol/openid-connect/token", StringComparison.Ordinal));

    public int AdminCalls(HttpMethod method) =>
        Calls.Count(call => call.Method == method && call.Path.StartsWith("/admin/", StringComparison.Ordinal));

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        lock (_calls)
        {
            _calls.Add((request.Method, request.RequestUri!.AbsolutePath, request.Headers.Authorization?.ToString()));
        }

        if (request.RequestUri!.AbsolutePath.EndsWith("/protocol/openid-connect/token", StringComparison.Ordinal))
        {
            OnToken?.Invoke(request);
            lock (TokenForms)
            {
                TokenForms.Add(request.Content!.ReadAsStringAsync(cancellationToken).GetAwaiter().GetResult());
            }

            var body = TokenBody.Length > 0
                ? TokenBody
                : $$"""{"access_token":"{{IdentityHarness.Token}}","expires_in":{{ExpiresIn}},"token_type":"Bearer"}""";
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)TokenStatus)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }

        return Task.FromResult(admin(request));
    }
}

internal sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}
