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

    [TestMethod]
    [Timeout(15_000)]
    public async Task PublisherChannelStillBeingCreated_StartTokenCancelled_StartStops()
    {
        // Arrange
        _brokerConnection.GetPublisherChannelAsync().Returns(new TaskCompletionSource<IPublisherChannel>().Task);
        using var cts = new CancellationTokenSource();
        var start = CreateManagerWithOneExchange().StartConsumingAsync(cts.Token);

        // Act
        cts.Cancel();

        // Assert
        var finished = await Task.WhenAny(start, Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false);
        Assert.AreSame(start, finished, "A cancelled token must end the start.");
        await Assert.ThrowsAsync<OperationCanceledException>(() => start).ConfigureAwait(false);
    }

    // The second start takes the lock after ConnectionClosing cancelled the first and before StopConsumingAsync takes it.
    [TestMethod]
    [Timeout(15_000)]
    public async Task StartWaitingForTheLock_ConnectionClosing_CancelsItToo()
    {
        // Arrange
        _brokerConnection.GetPublisherChannelAsync().Returns(new TaskCompletionSource<IPublisherChannel>().Task);
        var manager = CreateManagerWithOneExchange();
        var firstStart = manager.StartConsumingAsync();
        var secondStart = manager.StartConsumingAsync();

        // Act
        var closing = _connectionClosing!(_brokerConnection, EventArgs.Empty);

        // Assert
        var finished = await Task.WhenAny(closing, Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false);
        Assert.AreSame(closing, finished, "ConnectionClosing must not wait for a start that got the lock after it began.");
        await Assert.ThrowsAsync<OperationCanceledException>(() => firstStart).ConfigureAwait(false);
        await Assert.ThrowsAsync<OperationCanceledException>(() => secondStart).ConfigureAwait(false);
    }

    [TestMethod]
    [Timeout(15_000)]
    public async Task DeclaringExchanges_ConnectionClosing_CancelsTheDeclare()
    {
        // Arrange
        var publisherChannel = Substitute.For<IPublisherChannel>();
        var declareToken = CancellationToken.None;
        publisherChannel.DeclareExchangesAsync(Arg.Any<ExchangeCollection>(), Arg.Do<CancellationToken>(t => declareToken = t))
            .Returns(ci => Task.Delay(Timeout.Infinite, ci.Arg<CancellationToken>()));
        _brokerConnection.GetPublisherChannelAsync().Returns(Task.FromResult(publisherChannel));
        var start = CreateManagerWithOneExchange().StartConsumingAsync();

        // Act
        await _connectionClosing!(_brokerConnection, EventArgs.Empty).ConfigureAwait(false);

        // Assert
        Assert.IsTrue(declareToken.IsCancellationRequested, "The declare must be cancelled, not left waiting in the background.");
        await Assert.ThrowsAsync<OperationCanceledException>(() => start).ConfigureAwait(false);
    }

    [TestMethod]
    [Timeout(15_000)]
    public async Task DeclaringConsumerQueue_ConnectionClosing_CancelsTheDeclare()
    {
        // Arrange
        var consumerChannel = Substitute.For<IConsumerChannel>();
        var applyToken = CancellationToken.None;
        consumerChannel.ApplyConfigurations(
                Arg.Any<QueueConfiguration>(),
                Arg.Any<IList<BindingConfiguration>>(),
                Arg.Do<CancellationToken>(t => applyToken = t))
            .Returns(ci => Task.Delay(Timeout.Infinite, ci.Arg<CancellationToken>()));
        _brokerConnection.CreateConsumerChannelAsync().Returns(Task.FromResult(consumerChannel));
        _brokerConnection.GetPublisherChannelAsync().Returns(Task.FromResult(Substitute.For<IPublisherChannel>()));
        var start = CreateManagerWithOneConsumer().StartConsumingAsync();

        // Act
        var closing = _connectionClosing!(_brokerConnection, EventArgs.Empty);

        // Assert
        var finished = await Task.WhenAny(closing, Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false);
        Assert.AreSame(closing, finished, "ConnectionClosing must not wait for a queue declare it could cancel.");
        Assert.IsTrue(applyToken.IsCancellationRequested, "The queue declare must be cancelled, not left waiting in the background.");
        await Assert.ThrowsAsync<OperationCanceledException>(() => start).ConfigureAwait(false);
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
