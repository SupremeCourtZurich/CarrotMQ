using CarrotMQ.Core.Configuration;
using CarrotMQ.Core.MessageProcessing;
using CarrotMQ.Core.Telemetry;
using CarrotMQ.RabbitMQ.Configuration.Exchanges;
using CarrotMQ.RabbitMQ.Configuration.Queues;
using CarrotMQ.RabbitMQ.Connectivity;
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

    // Consumers that started before the host stopped must not outlive the stop.
    [TestMethod]
    [Timeout(15_000)]
    public async Task FirstConsumerStartedSecondStillWaiting_StartTokenCancelled_StopsTheFirstConsumer()
    {
        // Arrange
        var startedChannel = Substitute.For<IConsumerChannel>();
        var secondRequested = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _brokerConnection.GetPublisherChannelAsync().Returns(Task.FromResult(Substitute.For<IPublisherChannel>()));
        _brokerConnection.CreateConsumerChannelAsync()
            .Returns(
                _ => Task.FromResult(startedChannel),
                _ =>
                {
                    secondRequested.TrySetResult(true);
                    return new TaskCompletionSource<IConsumerChannel>().Task;
                });
        using var cts = new CancellationTokenSource();
        var start = CreateManagerWithTwoConsumers().StartConsumingAsync(cts.Token);
        await secondRequested.Task.ConfigureAwait(false);

        // Act
        cts.Cancel();

        // Assert
        await Assert.ThrowsAsync<OperationCanceledException>(() => start).ConfigureAwait(false);
        await startedChannel.Received(1).DisposeAsync().ConfigureAwait(false);
    }

    // A consumer whose start the host abandoned must not keep consuming once it subscribed.
    [TestMethod]
    [Timeout(15_000)]
    public async Task SecondConsumerStillSubscribing_StartTokenCancelled_StopsItOnceSubscribed()
    {
        // Arrange
        var firstChannel = Substitute.For<IConsumerChannel>();
        var secondChannel = Substitute.For<IConsumerChannel>();
        var subscribeRequested = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var subscribed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondDisposed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        secondChannel.StartConsumingAsync(default!, default, default, default!, default)
            .ReturnsForAnyArgs(_ =>
            {
                subscribeRequested.TrySetResult(true);
                return subscribed.Task;
            });
        secondChannel.DisposeAsync()
            .Returns(_ =>
            {
                secondDisposed.TrySetResult(true);
                return default(ValueTask);
            });
        _brokerConnection.GetPublisherChannelAsync().Returns(Task.FromResult(Substitute.For<IPublisherChannel>()));
        _brokerConnection.CreateConsumerChannelAsync().Returns(Task.FromResult(firstChannel), Task.FromResult(secondChannel));
        using var cts = new CancellationTokenSource();
        var start = CreateManagerWithTwoConsumers().StartConsumingAsync(cts.Token);
        await subscribeRequested.Task.ConfigureAwait(false);
        cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => start).ConfigureAwait(false);

        // Act
        subscribed.TrySetResult(true);

        // Assert
        var finished = await Task.WhenAny(secondDisposed.Task, Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false);
        Assert.AreSame(secondDisposed.Task, finished, "A consumer that subscribed after its start was abandoned must be stopped.");
    }

    // A started consumer whose stop fails must not leave the abandoned one for StopConsumingAsync.
    [TestMethod]
    [Timeout(15_000)]
    public async Task FirstConsumerStopFails_StartTokenCancelled_ConnectionClosingCompletes()
    {
        // Arrange
        var startedChannel = Substitute.For<IConsumerChannel>();
        startedChannel.StopConsumingAsync().Returns(Task.FromException(new InvalidOperationException("Stop failed.")));
        var secondRequested = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _brokerConnection.GetPublisherChannelAsync().Returns(Task.FromResult(Substitute.For<IPublisherChannel>()));
        _brokerConnection.CreateConsumerChannelAsync()
            .Returns(
                _ => Task.FromResult(startedChannel),
                _ =>
                {
                    secondRequested.TrySetResult(true);
                    return new TaskCompletionSource<IConsumerChannel>().Task;
                });
        var manager = CreateManagerWithTwoConsumers();
        using var cts = new CancellationTokenSource();
        var start = manager.StartConsumingAsync(cts.Token);
        await secondRequested.Task.ConfigureAwait(false);
        cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => start).ConfigureAwait(false);

        // Act
        var closing = _connectionClosing!(_brokerConnection, EventArgs.Empty);

        // Assert
        var finished = await Task.WhenAny(closing, Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false);
        Assert.AreSame(closing, finished, "ConnectionClosing must not wait for a consumer whose start was abandoned.");
    }

    // A started consumer whose stop failed must not keep the next start from starting every consumer.
    [TestMethod]
    [Timeout(15_000)]
    public async Task FirstConsumerStopFails_StartTokenCancelled_NextStartStartsBothConsumers()
    {
        // Arrange
        var startedChannel = Substitute.For<IConsumerChannel>();
        startedChannel.StopConsumingAsync().Returns(Task.FromException(new InvalidOperationException("Stop failed.")));
        var restartedChannel = Substitute.For<IConsumerChannel>();
        var secondRequested = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _brokerConnection.GetPublisherChannelAsync().Returns(Task.FromResult(Substitute.For<IPublisherChannel>()));
        _brokerConnection.CreateConsumerChannelAsync()
            .Returns(
                _ => Task.FromResult(startedChannel),
                _ =>
                {
                    secondRequested.TrySetResult(true);
                    return new TaskCompletionSource<IConsumerChannel>().Task;
                },
                _ => Task.FromResult(restartedChannel));
        var manager = CreateManagerWithTwoConsumers();
        using var cts = new CancellationTokenSource();
        var start = manager.StartConsumingAsync(cts.Token);
        await secondRequested.Task.ConfigureAwait(false);
        cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => start).ConfigureAwait(false);

        // Act
        await manager.StartConsumingAsync().ConfigureAwait(false);

        // Assert
        await restartedChannel.ReceivedWithAnyArgs(2).StartConsumingAsync(default!, default, default, default!, default).ConfigureAwait(false);
    }

    // A cancelled start must leave the manager startable again.
    [TestMethod]
    [Timeout(15_000)]
    public async Task ConsumerStillWaiting_StartTokenCancelled_NextStartStartsTheConsumer()
    {
        // Arrange
        var channel = Substitute.For<IConsumerChannel>();
        var firstRequested = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _brokerConnection.GetPublisherChannelAsync().Returns(Task.FromResult(Substitute.For<IPublisherChannel>()));
        _brokerConnection.CreateConsumerChannelAsync()
            .Returns(
                _ =>
                {
                    firstRequested.TrySetResult(true);
                    return new TaskCompletionSource<IConsumerChannel>().Task;
                },
                _ => Task.FromResult(channel));
        var manager = CreateManagerWithOneConsumer();
        using var cts = new CancellationTokenSource();
        var start = manager.StartConsumingAsync(cts.Token);
        await firstRequested.Task.ConfigureAwait(false);
        cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => start).ConfigureAwait(false);

        // Act
        await manager.StartConsumingAsync().ConfigureAwait(false);

        // Assert
        await channel.ReceivedWithAnyArgs(1).StartConsumingAsync(default!, default, default, default!, default).ConfigureAwait(false);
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

    private CarrotConsumerManager CreateManagerWithTwoConsumers()
    {
        var bindings = new BindingCollection();
        var queues = new QueueCollection();
        queues.AddClassic("queue-1").WithConsumer();
        queues.AddClassic("queue-2").WithConsumer();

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
