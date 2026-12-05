using System.Diagnostics;
using Cotejo.Api.IntegrationTests.Infrastructure;
using Cotejo.Data.Messaging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Cotejo.Api.IntegrationTests;

/// <summary>
/// Task #34: the Api calls <c>AddOutboxRelay()</c>, the factory turns the relay off explicitly, and
/// ServiceDefaults traces every <c>Cotejo.*</c> activity source (so the outbox activities are exported).
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class OutboxRelayHostingTests(ApiFixture api)
{
    [Fact]
    public void Factory_disables_the_outbox_relay_explicitly()
    {
        CotejoApiFactory.OutboxRelayEnabled.Should().Be("false");
        api.Factory.Services.GetRequiredService<IConfiguration>()["Outbox:Relay:Enabled"].Should().Be("false");
    }

    [Fact]
    public void Factory_disables_development_seeding_explicitly_and_the_shared_database_is_not_seeded()
    {
        CotejoApiFactory.DatabaseSeedOnStartup.Should().Be("false");
        api.Factory.Services.GetRequiredService<IConfiguration>()["Database:SeedOnStartup"].Should().Be("false");
    }

    [Fact]
    public void Api_runs_no_outbox_relay_hosted_service_while_the_flag_is_false()
    {
        api.Factory.Services.GetServices<IHostedService>().OfType<OutboxRelayHostedService>().Should().BeEmpty();
    }

    [Fact]
    public void Api_traces_the_Cotejo_Outbox_activity_source()
    {
        _ = api.Factory.Services; // starts the host, and with it the OpenTelemetry tracer provider

        using var source = new ActivitySource(OutboxTelemetry.ActivitySourceName);

        source.HasListeners().Should().BeTrue("ServiceDefaults adds the Cotejo.* sources to the tracer provider");
    }
}
