using Cotejo.Application.Abstractions.MultiTenancy;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Application.UnitTests.Abstractions.MultiTenancy;

/// <summary>Issue #123, ADR-0012 section 1: the scoped holder fails closed.</summary>
public class TenantContextTests
{
    private static readonly Guid Tenant = Guid.Parse("00000000-5eed-0000-0000-000000000001");

    private static ServiceProvider BuildProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTestMetrics();
        services.AddApplication();
        services.AddTestInfrastructurePorts();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    [Fact]
    public void Reading_the_tenant_when_none_was_resolved_throws_and_never_returns_a_default()
    {
        using var provider = BuildProvider();
        using var scope = provider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ITenantContext>();

        var read = () => context.TenantId;

        read.Should().Throw<InvalidOperationException>();
        context.TryGetTenantId(out var probed).Should().BeFalse();
        probed.Should().BeEmpty();
    }

    [Fact]
    public void Tenant_set_through_the_setter_is_what_the_context_reads_in_the_same_scope()
    {
        using var provider = BuildProvider();
        using var scope = provider.CreateScope();

        scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().Set(Tenant);

        var context = scope.ServiceProvider.GetRequiredService<ITenantContext>();
        context.TenantId.Should().Be(Tenant);
        context.TryGetTenantId(out var probed).Should().BeTrue();
        probed.Should().Be(Tenant);
    }

    [Fact]
    public void Each_scope_has_its_own_tenant()
    {
        using var provider = BuildProvider();
        using var first = provider.CreateScope();
        using var second = provider.CreateScope();

        first.ServiceProvider.GetRequiredService<ITenantContextSetter>().Set(Tenant);

        second.ServiceProvider.GetRequiredService<ITenantContext>().TryGetTenantId(out _).Should().BeFalse();
    }

    [Fact]
    public void Guid_Empty_is_rejected_and_leaves_the_scope_without_a_tenant()
    {
        using var provider = BuildProvider();
        using var scope = provider.CreateScope();
        var setter = scope.ServiceProvider.GetRequiredService<ITenantContextSetter>();

        var set = () => setter.Set(Guid.Empty);

        set.Should().Throw<ArgumentException>();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().TryGetTenantId(out _).Should().BeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Setting_twice_throws_whether_or_not_the_value_differs(bool sameValue)
    {
        using var provider = BuildProvider();
        using var scope = provider.CreateScope();
        var setter = scope.ServiceProvider.GetRequiredService<ITenantContextSetter>();
        setter.Set(Tenant);

        var again = () => setter.Set(sameValue ? Tenant : Guid.NewGuid());

        again.Should().Throw<InvalidOperationException>();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().TenantId.Should().Be(Tenant);
    }

    [Fact]
    public void Messages_and_ToString_never_carry_the_tenant_id()
    {
        using var provider = BuildProvider();
        using var scope = provider.CreateScope();
        var setter = scope.ServiceProvider.GetRequiredService<ITenantContextSetter>();
        setter.Set(Tenant);

        var again = () => setter.Set(Tenant);

        again.Should().Throw<InvalidOperationException>().Which.Message.Should().NotContain(Tenant.ToString());
        scope.ServiceProvider.GetRequiredService<ITenantContext>().ToString().Should().NotContain(Tenant.ToString());
    }
}
