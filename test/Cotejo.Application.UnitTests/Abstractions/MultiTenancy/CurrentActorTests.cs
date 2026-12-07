using Cotejo.Application.Abstractions.MultiTenancy;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Application.UnitTests.Abstractions.MultiTenancy;

/// <summary>Issue #140, ADR-0014 section 2: <see cref="ICurrentActor"/> gives kind, sub and azp, and is independent of the tenant.</summary>
public class CurrentActorTests
{
    private const string Subject = "7c1d5a52-0c9e-4f0e-9d2b-3a6f1e8b4c10";

    private static ServiceProvider BuildProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTestMetrics();
        services.AddApplication();
        services.AddTestInfrastructurePorts();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    [Theory]
    [InlineData(ActorKind.User, "cotejo-web")]
    [InlineData(ActorKind.Service, "cotejo-int-abc")]
    [InlineData(ActorKind.Platform, "cotejo-backoffice-dev")]
    [InlineData(ActorKind.Platform, null)]
    public void Actor_set_through_the_setter_is_what_the_accessor_reads_in_the_same_scope(ActorKind kind, string? clientId)
    {
        using var provider = BuildProvider();
        using var scope = provider.CreateScope();

        scope.ServiceProvider.GetRequiredService<ICurrentActorSetter>().Set(kind, Subject, clientId);

        var actor = scope.ServiceProvider.GetRequiredService<ICurrentActor>();
        actor.Kind.Should().Be(kind);
        actor.Subject.Should().Be(Subject);
        actor.ClientId.Should().Be(clientId);
    }

    [Fact]
    public void Reading_the_actor_when_none_was_resolved_throws()
    {
        using var provider = BuildProvider();
        using var scope = provider.CreateScope();
        var actor = scope.ServiceProvider.GetRequiredService<ICurrentActor>();

        ((Action)(() => _ = actor.Kind)).Should().Throw<InvalidOperationException>();
        ((Action)(() => _ = actor.Subject)).Should().Throw<InvalidOperationException>();
        ((Action)(() => _ = actor.ClientId)).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void A_platform_actor_has_no_tenant_and_reading_the_tenant_throws()
    {
        using var provider = BuildProvider();
        using var scope = provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<ICurrentActorSetter>().Set(ActorKind.Platform, Subject, "cotejo-backoffice-dev");
        var tenant = scope.ServiceProvider.GetRequiredService<ITenantContext>();

        var read = () => tenant.TenantId;

        read.Should().Throw<InvalidOperationException>();
        tenant.TryGetTenantId(out _).Should().BeFalse();
        scope.ServiceProvider.GetRequiredService<ICurrentActor>().Kind.Should().Be(ActorKind.Platform);
    }

    [Fact]
    public void The_actor_can_be_set_once_only()
    {
        using var provider = BuildProvider();
        using var scope = provider.CreateScope();
        var setter = scope.ServiceProvider.GetRequiredService<ICurrentActorSetter>();
        setter.Set(ActorKind.User, Subject, null);

        var again = () => setter.Set(ActorKind.User, Subject, null);

        again.Should().Throw<InvalidOperationException>();
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void An_empty_subject_is_refused(string subject)
    {
        using var provider = BuildProvider();
        using var scope = provider.CreateScope();

        var set = () => scope.ServiceProvider.GetRequiredService<ICurrentActorSetter>().Set(ActorKind.User, subject, null);

        set.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Two_scopes_do_not_share_an_actor_and_the_subject_never_appears_in_ToString_or_messages()
    {
        using var provider = BuildProvider();
        using var first = provider.CreateScope();
        using var second = provider.CreateScope();
        var setter = first.ServiceProvider.GetRequiredService<ICurrentActorSetter>();
        setter.Set(ActorKind.User, Subject, null);

        first.ServiceProvider.GetRequiredService<ICurrentActor>().ToString().Should().NotContain(Subject);
        var again = () => setter.Set(ActorKind.User, Subject, null);
        again.Should().Throw<InvalidOperationException>().Which.Message.Should().NotContain(Subject);
        var read = () => second.ServiceProvider.GetRequiredService<ICurrentActor>().Subject;
        read.Should().Throw<InvalidOperationException>();
    }
}
