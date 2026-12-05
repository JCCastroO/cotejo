using System.Reflection;
using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Ledger.IntegrationEvents;
using Cotejo.Data.IntegrationTests.Infrastructure;
using Cotejo.Data.IntegrationTests.Messaging.Fixtures;
using Cotejo.Data.IntegrationTests.Messaging.RelayLinkage.Consumer;
using Cotejo.Data.IntegrationTests.Messaging.RelayLinkage.Producer;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Data.IntegrationTests.Messaging;

/// <summary>
/// Task #31: a producer (<c>RelayLinkage.Producer</c>) and a consumer (<c>RelayLinkage.Consumer</c>) in
/// separate namespaces and separate hosts are linked only by the event name stored in the outbox row:
/// the producer's host has no handler, the consumer's host has no producer, and they share nothing in
/// memory, only PostgreSQL.
/// </summary>
[Collection(PostgreSqlCollection.Name)]
public sealed class RelayLinkageTests(PostgreSqlFixture postgres) : IAsyncLifetime
{
    private const string ProducerNamespace = "Cotejo.Data.IntegrationTests.Messaging.RelayLinkage.Producer";
    private const string ConsumerNamespace = "Cotejo.Data.IntegrationTests.Messaging.RelayLinkage.Consumer";

    private MigratedDatabase _database = null!;

    public async Task InitializeAsync()
    {
        _database = await MigratedDatabase.CreateAsync(postgres.ConnectionString, "outbox_relay_linkage");
        await _database.ExecuteAsync(ChargeImportHandler.CreateTableSql);
    }

    public async Task DisposeAsync() => await _database.DisposeAsync();

    [Fact]
    public async Task Producer_and_consumer_are_linked_only_by_the_event_name_and_the_outbox()
    {
        using var producerHost = RelayTestHost.Create(_database.ConnectionString, services => services.AddScoped<ChargeRecorder>());
        using var consumerHost = RelayTestHost.Create(
            _database.ConnectionString,
            services => services.AddIntegrationEventHandler<RelayTestChargeRecorded, ChargeImportHandler>());
        var tenantId = Guid.CreateVersion7();

        RelayTestChargeRecorded published;
        await using (var scope = producerHost.Services.CreateAsyncScope())
        {
            published = await scope.ServiceProvider.GetRequiredService<ChargeRecorder>()
                .RecordAsync(tenantId, "ch_77", 99.90m, CancellationToken.None);
        }

        (await ReadImportedChargesAsync()).Should().BeEmpty("publishing only writes the outbox; nothing calls the consumer");
        var row = (await _database.ReadOutboxStatesAsync()).Should().ContainSingle().Subject;
        row.Type.Should().Be(RelayTestEvents.ChargeRecordedName, "the outbox carries the stable event name, not a CLR type");

        (await consumerHost.Relay.ProcessBatchAsync(CancellationToken.None)).Should().Be(1);

        (await ReadImportedChargesAsync()).Should().Equal(new ImportedCharge(published.EventId, tenantId, "ch_77", 99.90m));
        (await _database.ReadOutboxStatesAsync()).Should().ContainSingle().Which.ProcessedAt.Should().NotBeNull();
    }

    [Fact]
    public void Producer_and_consumer_types_do_not_reference_each_other()
    {
        var types = typeof(RelayLinkageTests).Assembly.GetTypes();
        var producerTypes = types.Where(type => type.Namespace == ProducerNamespace).ToList();
        var consumerTypes = types.Where(type => type.Namespace == ConsumerNamespace).ToList();
        producerTypes.Should().Contain(typeof(ChargeRecorder));
        consumerTypes.Should().Contain(typeof(ChargeImportHandler));

        producerTypes.SelectMany(ReferencedTypes).Should().NotContain(type => type.Namespace == ConsumerNamespace);
        consumerTypes.SelectMany(ReferencedTypes).Should().NotContain(type => type.Namespace == ProducerNamespace);
        typeof(ChargeImportHandler).Should().Implement<IIntegrationEventHandler<RelayTestChargeRecorded>>(
            "the consumer depends only on the producer's public event contract");
    }

    // Types in member signatures (fields, properties, constructors and method parameters and returns).
    private static IEnumerable<Type> ReferencedTypes(Type type)
    {
        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        var fieldTypes = type.GetFields(All).Select(field => field.FieldType);
        var propertyTypes = type.GetProperties(All).Select(property => property.PropertyType);
        var methods = type.GetMethods(All).Cast<MethodBase>().Concat(type.GetConstructors(All));
        var methodTypes = methods.SelectMany(method => method.GetParameters().Select(parameter => parameter.ParameterType)
            .Concat(method is MethodInfo info ? [info.ReturnType] : []));
        return fieldTypes.Concat(propertyTypes).Concat(methodTypes).SelectMany(Unwrap);
    }

    private static IEnumerable<Type> Unwrap(Type type) =>
        type.IsGenericType ? [type, .. type.GetGenericArguments().SelectMany(Unwrap)] : [type];

    private Task<List<ImportedCharge>> ReadImportedChargesAsync() =>
        _database.QueryAsync(
            "SELECT event_id, tenant_id, charge_id, amount FROM relay_consumer.imported_charges",
            reader => new ImportedCharge(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetDecimal(3)));

    private sealed record ImportedCharge(Guid EventId, Guid TenantId, string ChargeId, decimal Amount);
}
