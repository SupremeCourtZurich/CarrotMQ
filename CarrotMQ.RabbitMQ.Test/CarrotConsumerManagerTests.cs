using CarrotMQ.Core.Configuration;
using CarrotMQ.Core.MessageProcessing;
using CarrotMQ.Core.Telemetry;
using CarrotMQ.RabbitMQ.Configuration.Exchanges;
using CarrotMQ.RabbitMQ.Configuration.Queues;
using CarrotMQ.RabbitMQ.Connectivity;
using CarrotMQ.RabbitMQ.Serialization;
using CarrotMQ.RabbitMQ.Test.Helper;
using Microsoft.Extensions.Options;
using NSubstitute;
using CarrotAsyncEventHandler = CarrotMQ.Core.Common.AsyncEventHandler<System.EventArgs>;

namespace CarrotMQ.RabbitMQ.Test;

[TestClass]
public class CarrotConsumerManagerTests
{
    private readonly IBrokerConnection _brokerConnection = Substitute.For<IBrokerConnection>();
    private CarrotAsyncEventHandler? _connectionClosing;

    // BrokerConnection.CloseAsync awaits ConnectionClosing before it disposes the channels that would end the wait.
    [TestMethod]
    [Timeout(15_000)]
    public async Task BrokerUnreachableWhileDeclaringExchanges_ConnectionClosing_Completes()
    {
        // Arrange
        var publisherChannel = await CreatePublisherChannelOfAnUnreachableBrokerAsync().ConfigureAwait(false);
        var start = CreateManagerWithOneExchange().StartConsumingAsync();

        try
        {
            // Act
            var closing = _connectionClosing!(_brokerConnection, EventArgs.Empty);

            // Assert
            var finished = await Task.WhenAny(closing, Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false);
            Assert.AreSame(closing, finished, "ConnectionClosing must not wait for a channel that only its caller's dispose would reopen.");
        }
        finally
        {
            await publisherChannel.DisposeAsync().ConfigureAwait(false);
            await Task.WhenAny(start, Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false);
        }
    }

    [TestMethod]
    [Timeout(15_000)]
    public async Task BrokerUnreachableWhileDeclaringConsumerQueue_ConnectionClosing_Completes()
    {
        // Arrange
        var consumerChannel = await CreateConsumerChannelOfAnUnreachableBrokerAsync().ConfigureAwait(false);
        _brokerConnection.GetPublisherChannelAsync().Returns(Task.FromResult(Substitute.For<IPublisherChannel>()));
        var start = CreateManagerWithOneConsumer().StartConsumingAsync();

        try
        {
            // Act
            var closing = _connectionClosing!(_brokerConnection, EventArgs.Empty);

            // Assert
            var finished = await Task.WhenAny(closing, Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false);
            Assert.AreSame(closing, finished, "ConnectionClosing must not wait for a consumer channel that stays closed.");
        }
        finally
        {
            if (!consumerChannel.IsDisposed) await consumerChannel.DisposeAsync().ConfigureAwait(false);
            await Task.WhenAny(start, Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false);
        }
    }

    // CloseAsync holds the lock GetPublisherChannelAsync needs while it raises ConnectionClosing.
    [TestMethod]
    [Timeout(15_000)]
    public async Task PublisherChannelStillBeingCreated_ConnectionClosing_Completes()
    {
        // Arrange
        var channelCreation = new TaskCompletionSource<IPublisherChannel>(TaskCreationOptions.RunContinuationsAsynchronously);
        _brokerConnection.GetPublisherChannelAsync().Returns(channelCreation.Task);
        var start = CreateManagerWithOneExchange().StartConsumingAsync();

        try
        {
            // Act
            var closing = _connectionClosing!(_brokerConnection, EventArgs.Empty);

            // Assert
            var finished = await Task.WhenAny(closing, Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false);
            Assert.AreSame(closing, finished, "ConnectionClosing must not wait for a publisher channel that CloseAsync itself blocks.");
        }
        finally
        {
            channelCreation.TrySetCanceled();
            await Task.WhenAny(start, Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false);
        }
    }

    // BrokerConnection.CloseAsync ends the ConnectAsync wait inside CreateConsumerChannelAsync before it raises ConnectionClosing.
    [TestMethod]
    [Timeout(15_000)]
    public async Task ConsumerChannelCreationEndedByTheClose_ConnectionClosing_Succeeds()
    {
        // Arrange
        _brokerConnection.CreateConsumerChannelAsync()
            .Returns(Task.FromException<IConsumerChannel>(new ObjectDisposedException(nameof(BrokerConnection))));
        _brokerConnection.GetPublisherChannelAsync().Returns(Task.FromResult(Substitute.For<IPublisherChannel>()));
        var start = CreateManagerWithOneConsumer().StartConsumingAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => start).ConfigureAwait(false);

        // Act
        var closing = _connectionClosing!(_brokerConnection, EventArgs.Empty);

        // Assert
        await closing.ConfigureAwait(false);
    }

    private async Task<IPublisherChannel> CreatePublisherChannelOfAnUnreachableBrokerAsync()
    {
        var publisherChannel = await UnreachableBroker.CreateChannelAsync(
                connection => PublisherChannel.CreateAsync(connection, TimeSpan.FromHours(1), new ProtocolSerializer(), TestLoggerFactory.Instance))
            .ConfigureAwait(false);
        _brokerConnection.GetPublisherChannelAsync().Returns(Task.FromResult(publisherChannel));

        return publisherChannel;
    }

    private async Task<CarrotChannel> CreateConsumerChannelOfAnUnreachableBrokerAsync()
    {
        var consumerChannel = await UnreachableBroker.CreateChannelAsync(
                connection => ConsumerChannel.CreateAsync(connection, TimeSpan.FromHours(1), new ProtocolSerializer(), TestLoggerFactory.Instance))
            .ConfigureAwait(false);
        _brokerConnection.CreateConsumerChannelAsync().Returns(Task.FromResult(consumerChannel));

        return (CarrotChannel)consumerChannel;
    }

    private CarrotConsumerManager CreateManagerWithOneExchange()
    {
        var bindings = new BindingCollection();
        var exchanges = new ExchangeCollection(bindings);
        exchanges.AddDirect("exchange");

        return CreateManager(bindings, exchanges, new QueueCollection());
    }

    private CarrotConsumerManager CreateManagerWithOneConsumer()
    {
        var bindings = new BindingCollection();
        var queues = new QueueCollection();
        queues.AddClassic("queue").WithConsumer();

        return CreateManager(bindings, new ExchangeCollection(bindings), queues);
    }

    private CarrotConsumerManager CreateManager(BindingCollection bindings, ExchangeCollection exchanges, QueueCollection queues)
    {
        _brokerConnection.ConnectionClosing += Arg.Do<CarrotAsyncEventHandler>(h => _connectionClosing = h);

        return new CarrotConsumerManager(
            bindings,
            exchanges,
            queues,
            Substitute.For<IMessageDistributor>(),
            _brokerConnection,
            Substitute.For<ICarrotMetricsRecorder>(),
            Substitute.For<IRoutingKeyResolver>(),
            Options.Create(new CarrotTracingOptions()),
            TestLoggerFactory.Instance);
    }
}
