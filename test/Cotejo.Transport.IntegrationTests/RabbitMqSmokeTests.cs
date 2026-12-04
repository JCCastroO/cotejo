using System.Text;
using Cotejo.Transport.IntegrationTests.Infrastructure;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Cotejo.Transport.IntegrationTests;

[Collection(RabbitMqCollection.Name)]
public sealed class RabbitMqSmokeTests(RabbitMqFixture rabbitMq)
{
    private static readonly TimeSpan ConsumeTimeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Container_publishes_and_consumes_one_message_on_a_temporary_queue()
    {
        await using var connection = await CreateConnectionAsync();
        await using var channel = await connection.CreateChannelAsync();

        // Server-named, exclusive, auto-delete queue: removed when the connection closes.
        var queue = await channel.QueueDeclareAsync(
            queue: string.Empty, durable: false, exclusive: true, autoDelete: true);

        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += (_, delivery) =>
        {
            received.TrySetResult(Encoding.UTF8.GetString(delivery.Body.Span));
            return Task.CompletedTask;
        };
        await channel.BasicConsumeAsync(queue.QueueName, autoAck: true, consumer);

        var message = $"cotejo:{Guid.NewGuid():N}";
        await channel.BasicPublishAsync(
            exchange: string.Empty, routingKey: queue.QueueName, body: Encoding.UTF8.GetBytes(message));

        var body = await received.Task.WaitAsync(ConsumeTimeout);

        body.Should().Be(message);
    }

    [Fact]
    public async Task Container_runs_the_pinned_RabbitMQ_version()
    {
        await using var connection = await CreateConnectionAsync();

        var version = Encoding.UTF8.GetString((byte[])connection.ServerProperties!["version"]!);

        version.Should().StartWith("4.4.");
    }

    private Task<IConnection> CreateConnectionAsync() =>
        new ConnectionFactory { Uri = new Uri(rabbitMq.ConnectionString) }.CreateConnectionAsync();
}
