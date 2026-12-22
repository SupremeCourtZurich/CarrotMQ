using System.Diagnostics;
using CarrotMQ.Core.Configuration;
using CarrotMQ.Core.MessageProcessing;
using CarrotMQ.Core.MessageProcessing.Delivery;
using CarrotMQ.Core.Protocol;
using CarrotMQ.Core.Telemetry;
using CarrotMQ.RabbitMQ.Configuration.Queues;
using CarrotMQ.RabbitMQ.Connectivity;
using CarrotMQ.RabbitMQ.Test.Helper;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace CarrotMQ.RabbitMQ.Test;

[TestClass]
public class CarrotConsumerTests
{
    private readonly TaskCompletionSource<bool> _consumerStarted = new(false);
    private readonly TaskCompletionSource<bool> _messageDistributorDelayTask = new(false);
    private IBrokerConnection _brokerConnection = null!;

    private Func<CarrotMessage, Task<DeliveryStatus>> _consumeAsyncFunc = null!;
    private IMessageDistributor _messageDistributor = null!;

    [TestInitialize]
    public void Setup()
    {
        _messageDistributor = Substitute.For<IMessageDistributor>();

        var consumerChannel = Substitute.For<IConsumerChannel>();
        consumerChannel.ApplyConfigurations(Arg.Any<QueueConfiguration>(), Arg.Any<IList<BindingConfiguration>>()).Returns(Task.CompletedTask);
        consumerChannel.When(c => c.StartConsumingAsync(
                Arg.Any<string>(),
                Arg.Any<ushort>(),
                Arg.Any<ushort>(),
                Arg.Any<Func<CarrotMessage, Task<DeliveryStatus>>>(),
                Arg.Any<IDictionary<string, object?>?>()))
            .Do(info => { _consumeAsyncFunc = info.Arg<Func<CarrotMessage, Task<DeliveryStatus>>>(); });
        _brokerConnection = Substitute.For<IBrokerConnection>();
        _brokerConnection.CreateConsumerChannelAsync().Returns(consumerChannel);
    }

    [TestMethod]
    [Timeout(30_000)]
    public async Task CarrotConsumer_graceful_shutdown_while_consuming()
    {
        _messageDistributor.DistributeAsync(Arg.Any<CarrotMessage>(), Arg.Any<CancellationToken>())
            .Returns(async _ =>
            {
                _consumerStarted.SetResult(true);
                await _messageDistributorDelayTask.Task.ConfigureAwait(false);

                return DeliveryStatus.Ack;
            });
        var consumer = CreateConsumer();

        // Start consumer
        await consumer.InitializeAsync().ConfigureAwait(false);

        // Start processing of a new CarrotMessage (configured to be handled by our TestHandlerCaller)
        var consumeTask = ConsumeCarrotMessageAsync();
        await _consumerStarted.Task.ConfigureAwait(false);

        var stoppingTask = consumer.DisposeAsync();

        await Task.Delay(50).ConfigureAwait(false);

        // Let the message handling (the consume task) finish
        _messageDistributorDelayTask.SetResult(true);
        var deliveryStatus = await consumeTask.ConfigureAwait(false);

        // Wait for our stop task to finish the shutdown
        await stoppingTask.ConfigureAwait(false);

        await consumer.DisposeAsync().ConfigureAwait(false);

        Assert.AreEqual(DeliveryStatus.Ack, deliveryStatus);
    }

    [TestMethod]
    [Timeout(30_000)]
    public async Task CarrotConsumer_graceful_shutdown_with_MessageProcessingTimeout()
    {
        _messageDistributor.DistributeAsync(Arg.Any<CarrotMessage>(), Arg.Any<CancellationToken>())
            .Returns(async x =>
            {
                _consumerStarted.SetResult(true);
                var token = x.Arg<CancellationToken>();

                while (!token.IsCancellationRequested)
                {
                    await Task.Delay(100, CancellationToken.None).ConfigureAwait(false);
                }

                return DeliveryStatus.Ack;
            });
        var consumer = CreateConsumer(50);

        // Start consumer
        await consumer.InitializeAsync().ConfigureAwait(false);

        // Start processing of a new CarrotMessage (configured to be handled by our TestHandlerCaller)
        var consumeTask = ConsumeCarrotMessageAsync();
        await _consumerStarted.Task.ConfigureAwait(false);

        var stoppingTask = consumer.DisposeAsync();

        await Task.Delay(50).ConfigureAwait(false);

        // Let the message handling (the consume task) finish
        var deliveryStatus = await consumeTask.ConfigureAwait(false);

        // Wait for our stop task to finish the shutdown
        await stoppingTask.ConfigureAwait(false);

        await consumer.DisposeAsync().ConfigureAwait(false);

        Assert.AreEqual(DeliveryStatus.Ack, deliveryStatus);
    }

    [TestMethod]
    [Timeout(30_000)]
    public async Task CarrotConsumer_consume_with_Exception()
    {
        _messageDistributor.DistributeAsync(Arg.Any<CarrotMessage>(), Arg.Any<CancellationToken>())
            .Returns<Task>(_ => throw new Exception("test"));
        var consumer = CreateConsumer();

        await consumer.InitializeAsync().ConfigureAwait(false);

        _messageDistributorDelayTask.SetException(new Exception("test"));

        var deliveryStatus = await ConsumeCarrotMessageAsync().ConfigureAwait(false);

        Assert.AreEqual(DeliveryStatus.Reject, deliveryStatus);

        await consumer.DisposeAsync().ConfigureAwait(false);
    }

    [TestMethod]
    [Timeout(30_000)]
    public async Task CarrotConsumer_logs_an_unhandled_exception_inside_the_consumer_span()
    {
        // Arrange
        using var listener = ListenToCarrotActivities();
        var exception = new InvalidOperationException("test");
        _messageDistributor.DistributeAsync(Arg.Any<CarrotMessage>(), Arg.Any<CancellationToken>())
            .Returns<Task<DeliveryStatus>>(_ => throw exception);
        var logger = new CapturingLogger<CarrotConsumer>();
        var consumer = CreateConsumer(logger: logger);
        await consumer.InitializeAsync().ConfigureAwait(false);
        var messageId = Guid.NewGuid();
        Activity? consumerActivity = null;
        listener.ActivityStarted = a => consumerActivity = a;

        // Act
        var deliveryStatus = await _consumeAsyncFunc(new CarrotMessage(new CarrotHeader { MessageId = messageId }, string.Empty))
            .ConfigureAwait(false);

        // Assert
        Assert.AreEqual(DeliveryStatus.Reject, deliveryStatus);
        Assert.IsNotNull(consumerActivity);
        var error = logger.Records.Single(r => r.Level == LogLevel.Error);
        Assert.AreEqual(consumerActivity.TraceId, error.TraceId);
        Assert.AreEqual(consumerActivity.SpanId, error.SpanId);
        Assert.IsTrue(error.InScope, "The error must be logged inside the message's log scope.");
        Assert.Contains(messageId.ToString(), error.Message, StringComparison.Ordinal);
        Assert.AreEqual(ActivityStatusCode.Error, consumerActivity.Status);
        Assert.IsTrue(
            consumerActivity.Events.Any(e => string.Equals(e.Name, "exception", StringComparison.Ordinal)),
            "The exception must be recorded on the span.");

        await consumer.DisposeAsync().ConfigureAwait(false);
    }

    [TestMethod]
    [Timeout(30_000)]
    public async Task CarrotConsumer_restores_baggage_per_message_without_leaking_it()
    {
        // Arrange
        var seen = new List<string?>();
        _messageDistributor.DistributeAsync(Arg.Any<CarrotMessage>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                seen.Add(OpenTelemetry.Baggage.GetBaggage("tenant"));

                return Task.FromResult(DeliveryStatus.Ack);
            });
        var consumer = CreateConsumer();
        await consumer.InitializeAsync().ConfigureAwait(false);

        // Act
        await _consumeAsyncFunc(new CarrotMessage(new CarrotHeader { Baggage = "tenant=zh" }, string.Empty)).ConfigureAwait(false);
        await _consumeAsyncFunc(new CarrotMessage(new CarrotHeader(), string.Empty)).ConfigureAwait(false);

        // Assert
        CollectionAssert.AreEqual(new[] { "zh", null }, seen);
        Assert.IsNull(OpenTelemetry.Baggage.GetBaggage("tenant"));

        await consumer.DisposeAsync().ConfigureAwait(false);
    }

    [TestMethod]
    [Timeout(30_000)]
    public async Task CarrotConsumer_does_not_leak_baggage_into_a_shared_baggage_holder()
    {
        // Arrange
        var seen = new List<string?>();
        _messageDistributor.DistributeAsync(Arg.Any<CarrotMessage>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                seen.Add(OpenTelemetry.Baggage.GetBaggage("tenant"));

                return Task.FromResult(DeliveryStatus.Ack);
            });
        var consumer = CreateConsumer();
        await consumer.InitializeAsync().ConfigureAwait(false);
        // A host that sets Baggage.Current at startup creates the holder the dispatching context shares.
        OpenTelemetry.Baggage.Current = OpenTelemetry.Baggage.Create(new Dictionary<string, string>(StringComparer.Ordinal) { ["service"] = "host" });

        try
        {
            // Act
            await _consumeAsyncFunc(new CarrotMessage(new CarrotHeader { Baggage = "tenant=zh" }, string.Empty)).ConfigureAwait(false);
            await _consumeAsyncFunc(new CarrotMessage(new CarrotHeader(), string.Empty)).ConfigureAwait(false);

            // Assert
            CollectionAssert.AreEqual(new[] { "zh", null }, seen);
            Assert.IsNull(OpenTelemetry.Baggage.GetBaggage("tenant"));
            Assert.AreEqual("host", OpenTelemetry.Baggage.GetBaggage("service"));
        }
        finally
        {
            OpenTelemetry.Baggage.Current = default;
            await consumer.DisposeAsync().ConfigureAwait(false);
        }
    }

    [TestMethod]
    [Timeout(30_000)]
    public async Task CarrotConsumer_keeps_each_concurrent_message_baggage_with_a_shared_baggage_holder()
    {
        // Arrange
        var secondStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstRead = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? firstSeen = "unset";
        string? secondSeen = "unset";
        _messageDistributor.DistributeAsync(
                Arg.Is<CarrotMessage>(m => string.Equals(m.Header.Baggage, "tenant=zh", StringComparison.Ordinal)),
                Arg.Any<CancellationToken>())
            .Returns(async _ =>
            {
                await secondStarted.Task.ConfigureAwait(false);
                firstSeen = OpenTelemetry.Baggage.GetBaggage("tenant");
                firstRead.SetResult(true);

                return DeliveryStatus.Ack;
            });
        _messageDistributor.DistributeAsync(
                Arg.Is<CarrotMessage>(m => string.Equals(m.Header.Baggage, "tenant=be", StringComparison.Ordinal)),
                Arg.Any<CancellationToken>())
            .Returns(async _ =>
            {
                secondStarted.SetResult(true);
                await firstRead.Task.ConfigureAwait(false);
                secondSeen = OpenTelemetry.Baggage.GetBaggage("tenant");

                return DeliveryStatus.Ack;
            });
        var consumer = CreateConsumer();
        await consumer.InitializeAsync().ConfigureAwait(false);
        // A host that sets Baggage.Current at startup creates the holder the dispatching context shares.
        OpenTelemetry.Baggage.Current = OpenTelemetry.Baggage.Create(new Dictionary<string, string>(StringComparer.Ordinal) { ["service"] = "host" });

        try
        {
            // Act
            var first = _consumeAsyncFunc(new CarrotMessage(new CarrotHeader { Baggage = "tenant=zh" }, string.Empty));
            var second = _consumeAsyncFunc(new CarrotMessage(new CarrotHeader { Baggage = "tenant=be" }, string.Empty));
            await Task.WhenAll(first, second).ConfigureAwait(false);

            // Assert
            Assert.AreEqual("zh", firstSeen);
            Assert.AreEqual("be", secondSeen);
            Assert.IsNull(OpenTelemetry.Baggage.GetBaggage("tenant"));
            Assert.AreEqual("host", OpenTelemetry.Baggage.GetBaggage("service"));
        }
        finally
        {
            OpenTelemetry.Baggage.Current = default;
            await consumer.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static ActivityListener ListenToCarrotActivities()
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => string.Equals(source.Name, Names.CarrotActivitySourceName, StringComparison.Ordinal),
            Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(listener);

        return listener;
    }

    private CarrotConsumer CreateConsumer(int? messageProcessingTimeout = null, ILogger<CarrotConsumer>? logger = null)
    {
        var consumerConfig = new ConsumerConfiguration { AckCount = 1 };
        if (messageProcessingTimeout != null) consumerConfig.MessageProcessingTimeout = TimeSpan.FromMilliseconds(messageProcessingTimeout.Value);

        var config = new QueueConfiguration
        {
            QueueName = "no-queue",
            ConsumerConfiguration = consumerConfig
        };

        return new CarrotConsumer(
            config,
            [],
            _messageDistributor,
            _brokerConnection,
            logger ?? TestLoggerFactory.CreateLogger<CarrotConsumer>(),
            Substitute.For<ICarrotMetricsRecorder>(),
            Options.Create(new CarrotTracingOptions()));
    }

    private async Task<DeliveryStatus> ConsumeCarrotMessageAsync()
    {
        var carrotMessage = new CarrotMessage(new CarrotHeader { MessageId = Guid.NewGuid() }, string.Empty);

        return await _consumeAsyncFunc(carrotMessage).ConfigureAwait(false);
    }
}