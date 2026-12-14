using Cotejo.Application.Abstractions.MultiTenancy;
using Cotejo.Application.Tenancy;
using Cotejo.Application.Tenancy.Resolution;
using Cotejo.Domain.Results;
using Cotejo.Domain.Tenancy;
using Microsoft.Extensions.Logging.Testing;

namespace Cotejo.Application.UnitTests.Tenancy;

/// <summary>Issue #136, ADR-0014 sections 10 and 11: the active-tenant check, its cache and its failure mode.</summary>
public sealed class ActiveTenantResolverTests
{
    private static readonly Guid TenantId = Guid.Parse("00000000-5eed-0000-0000-0000000000a1");

    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero));
    private readonly ITenantRepository _tenants = Substitute.For<ITenantRepository>();
    private readonly FakeLogger<ActiveTenantResolver> _logger = new();
    private readonly ActiveTenantResolver _resolver;

    public ActiveTenantResolverTests()
    {
        _resolver = new ActiveTenantResolver(_tenants, new TenantStatusCache(_clock), _logger);
    }

    private static Tenant TenantWith(TenantStatus status)
    {
        var now = DateTimeOffset.UnixEpoch;
        var tenant = Tenant.Create(TenantId, "Fake Ltda", Cnpj.Create("11.222.333/0001-81").Value, now).Value;
        if (status != TenantStatus.Pending)
        {
            tenant.Activate(now);
        }

        if (status == TenantStatus.Suspended)
        {
            tenant.Suspend();
        }

        return tenant;
    }

    private void Registry(Tenant? tenant) =>
        _tenants.GetByIdAsync(TenantId, Arg.Any<CancellationToken>()).Returns(tenant);

    [Theory]
    [InlineData(ActorKind.User)]
    [InlineData(ActorKind.Service)]
    public async Task Active_tenant_resolves_to_its_id_for_user_and_service(ActorKind kind)
    {
        Registry(TenantWith(TenantStatus.Active));

        var result = await _resolver.ResolveAsync(TenantId, kind, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(TenantId);
    }

    [Theory]
    [InlineData(ActorKind.User, TenantStatus.Pending)]
    [InlineData(ActorKind.Service, TenantStatus.Pending)]
    [InlineData(ActorKind.User, TenantStatus.Suspended)]
    [InlineData(ActorKind.Service, TenantStatus.Suspended)]
    public async Task Pending_and_suspended_tenants_are_inactive_for_user_and_service(ActorKind kind, TenantStatus status)
    {
        Registry(TenantWith(status));

        var result = await _resolver.ResolveAsync(TenantId, kind, CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("auth.tenant_inactive");
        result.Error.Message.Should().NotContain(TenantId.ToString());
    }

    [Theory]
    [InlineData(ActorKind.User)]
    [InlineData(ActorKind.Service)]
    public async Task Unknown_tenant_is_inactive_for_user_and_service(ActorKind kind)
    {
        Registry(null);

        var result = await _resolver.ResolveAsync(TenantId, kind, CancellationToken.None);

        result.Error.Code.Should().Be("auth.tenant_inactive");
    }

    [Fact]
    public async Task Platform_actor_skips_the_check_and_never_reads_the_registry()
    {
        var result = await _resolver.ResolveAsync(TenantId, ActorKind.Platform, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        await _tenants.DidNotReceiveWithAnyArgs().GetByIdAsync(default, default);
    }

    [Fact]
    public async Task Active_answer_is_cached_for_30_seconds_then_the_registry_is_read_again()
    {
        Registry(TenantWith(TenantStatus.Active));
        await _resolver.ResolveAsync(TenantId, ActorKind.User, CancellationToken.None);

        _clock.Advance(TimeSpan.FromSeconds(29));
        await _resolver.ResolveAsync(TenantId, ActorKind.Service, CancellationToken.None);
        await _tenants.Received(1).GetByIdAsync(TenantId, Arg.Any<CancellationToken>());

        _clock.Advance(TimeSpan.FromSeconds(2));
        await _resolver.ResolveAsync(TenantId, ActorKind.User, CancellationToken.None);
        await _tenants.Received(2).GetByIdAsync(TenantId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Suspension_is_rejected_within_the_ttl()
    {
        Registry(TenantWith(TenantStatus.Active));
        (await _resolver.ResolveAsync(TenantId, ActorKind.User, CancellationToken.None)).IsSuccess.Should().BeTrue();

        Registry(TenantWith(TenantStatus.Suspended));
        _clock.Advance(TenantStatusCache.ActiveTtl + TimeSpan.FromSeconds(1));

        var result = await _resolver.ResolveAsync(TenantId, ActorKind.User, CancellationToken.None);

        result.Error.Code.Should().Be("auth.tenant_inactive");
        TenantStatusCache.ActiveTtl.Should().Be(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task Unknown_tenant_is_negatively_cached_for_5_seconds_then_picked_up_when_activated()
    {
        Registry(null);
        await _resolver.ResolveAsync(TenantId, ActorKind.User, CancellationToken.None);

        _clock.Advance(TimeSpan.FromSeconds(4));
        Registry(TenantWith(TenantStatus.Active));
        (await _resolver.ResolveAsync(TenantId, ActorKind.User, CancellationToken.None)).IsFailure.Should().BeTrue();

        _clock.Advance(TimeSpan.FromSeconds(2));
        (await _resolver.ResolveAsync(TenantId, ActorKind.User, CancellationToken.None)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Registry_failure_fails_closed_as_unavailable_without_the_id_or_message_in_the_log_and_is_not_cached()
    {
        _tenants.GetByIdAsync(TenantId, Arg.Any<CancellationToken>())
            .Returns<Tenant?>(_ => throw new InvalidOperationException($"Host=secret;Tenant={TenantId}"));

        var result = await _resolver.ResolveAsync(TenantId, ActorKind.User, CancellationToken.None);

        result.Error.Kind.Should().Be(ErrorKind.Unavailable);
        _logger.Collector.GetSnapshot().Should().ContainSingle();
        var rendered = string.Join(' ', _logger.Collector.GetSnapshot().Select(record => record.Message));
        rendered.Should().NotContain(TenantId.ToString()).And.NotContain("secret");

        Registry(TenantWith(TenantStatus.Active));
        (await _resolver.ResolveAsync(TenantId, ActorKind.User, CancellationToken.None)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Cancellation_is_not_turned_into_unavailable()
    {
        _tenants.GetByIdAsync(TenantId, Arg.Any<CancellationToken>())
            .Returns<Tenant?>(_ => throw new OperationCanceledException());

        var act = async () => await _resolver.ResolveAsync(TenantId, ActorKind.User, CancellationToken.None);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }
}
