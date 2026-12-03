using CarrotMQ.Core.Configuration;
using CarrotMQ.Core.Dto;
using CarrotMQ.Core.Dto.Internals;
using CarrotMQ.Core.Handlers;
using CarrotMQ.Core.Handlers.HandlerResults;
using CarrotMQ.Core.MessageProcessing;
using CarrotMQ.Core.MessageProcessing.Delivery;
using CarrotMQ.Core.MessageProcessing.Middleware;
using CarrotMQ.Core.Protocol;
using CarrotMQ.Core.Serialization;
using CarrotMQ.Core.Telemetry;
using CarrotMQ.Core.Test.Helper;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace CarrotMQ.Core.Test.MessageProcessing;

[TestClass]
public class MessageDistributorTest
{
    private static List<TestCommand> s_handledMessages = new();
    private static TaskCompletionSource<bool> s_handlerStarted = new();
    private readonly ICarrotSerializer _carrotSerializer = new DefaultCarrotSerializer();

    private IDependencyInjector _dependencyInjector = null!;
    private HandlerCollection _handlerConfiguration = null!;
    private IMessageDistributor _messageDistributor = null!;

    [TestInitialize]
    public void Setup()
    {
        s_handledMessages = new List<TestCommand>();
        s_handlerStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        _dependencyInjector = Substitute.For<IDependencyInjector>();
        _dependencyInjector.CreateAsyncScope().Returns(_dependencyInjector);
        _dependencyInjector.GetCarrotSerializer().Returns(_carrotSerializer);
        _dependencyInjector.GetMiddlewareProcessor().Returns(new MiddlewareProcessor(Array.Empty<ICarrotMiddleware>()));

        _handlerConfiguration = new HandlerCollection(new ServiceCollection(), new BindingCollection());
        _messageDistributor = new MessageDistributor(
            _dependencyInjector,
            _handlerConfiguration,
            new ResponseSender(
                Substitute.For<ITransport>(),
                _carrotSerializer,
                Substitute.For<ICarrotMetricsRecorder>(),
                TestLoggerFactory.CreateLogger<ResponseSender>()),
            TestLoggerFactory.CreateLogger<MessageDistributor>());
    }

    [TestMethod]
    public async Task Command_processor()
    {
        _handlerConfiguration.AddCommand<BounceCommandHandler, TestCommand, TestResponse>();
        _dependencyInjector.CreateHandler<BounceCommandHandler, TestCommand, TestResponse>().Returns(new BounceCommandHandler());
        var runId = Guid.NewGuid();
        var cmd = new TestCommand { RequestRunId = runId };
        var requestCarrotHeader = new CarrotHeader
        {
            CalledMethod = typeof(TestCommand).FullName!,
            ReplyRoutingKey = "MyRoutingKey"
        };
        CarrotMessage message = new(requestCarrotHeader, _carrotSerializer.Serialize(cmd));

        var deliveryStatus = await _messageDistributor.DistributeAsync(message, CancellationToken.None);

        Assert.AreEqual(DeliveryStatus.Ack, deliveryStatus, nameof(DeliveryStatus));
        Assert.HasCount(1, s_handledMessages, "handled messages count");
        Assert.AreEqual(runId, s_handledMessages.First().RequestRunId, "dto id");
    }

    [TestMethod]
    public async Task Command_response_processor()
    {
        _handlerConfiguration.AddResponse<ResponseHandler, TestCommand, TestResponse>();
        _dependencyInjector.CreateHandler<ResponseHandler, CarrotResponse<TestCommand, TestResponse>, NoResponse>().Returns(new ResponseHandler());
        var header = new CarrotHeader
        {
            CalledMethod = "Response:" + typeof(TestCommand).FullName,
            ReplyRoutingKey = "MyRoutingKey",
            IncludeRequestPayloadInResponse = true
        };
        _carrotSerializer.Serialize(new TestCommand());

        var responsePayload = _carrotSerializer.Serialize(
            new CarrotResponse
            {
                Content = new TestResponse(),
                StatusCode = CarrotStatusCode.Ok
            });
        CarrotMessage message = new(header, responsePayload);

        var deliveryStatus = await _messageDistributor.DistributeAsync(message, CancellationToken.None);

        Assert.AreEqual(DeliveryStatus.Ack, deliveryStatus, nameof(DeliveryStatus));
        Assert.HasCount(1, s_handledMessages, "handled messages count");
    }

    [TestMethod]
    public async Task Timeout_by_global_Max_Processing_Time()
    {
        _handlerConfiguration.AddCommand<EndlessCommandHandler, TestCommand, TestResponse>();
        _dependencyInjector.CreateHandler<EndlessCommandHandler, TestCommand, TestResponse>().Returns(new EndlessCommandHandler());
        var header = new CarrotHeader
        {
            CalledMethod = typeof(TestCommand).FullName!,
            ReplyRoutingKey = "MyRoutingKey"
        };
        var cmd = new TestCommand();
        CarrotMessage message = new(header, _carrotSerializer.Serialize(cmd));
        using var cts = new CancellationTokenSource(50);

        var deliveryStatus = await _messageDistributor.DistributeAsync(message, cts.Token).ConfigureAwait(false);

        Assert.AreEqual(DeliveryStatus.Ack, deliveryStatus, nameof(DeliveryStatus));
        Assert.HasCount(1, s_handledMessages, "handled messages count");
    }

    [TestMethod]
    public async Task Timeout_by_Context_Ttl()
    {
        _handlerConfiguration.AddCommand<EndlessCommandHandler, TestCommand, TestResponse>();
        _dependencyInjector.CreateHandler<EndlessCommandHandler, TestCommand, TestResponse>().Returns(new EndlessCommandHandler());
        var header = new CarrotHeader
        {
            CalledMethod = typeof(TestCommand).FullName!,
            ReplyRoutingKey = "MyRoutingKey",
            MessageProperties = new MessageProperties { Ttl = 50 }
        };
        var cmd = new TestCommand();
        CarrotMessage message = new(header, _carrotSerializer.Serialize(cmd));

        var deliveryStatus = await _messageDistributor.DistributeAsync(message, CancellationToken.None).ConfigureAwait(false);

        Assert.AreEqual(DeliveryStatus.Ack, deliveryStatus, nameof(DeliveryStatus));
        Assert.HasCount(1, s_handledMessages, "handled messages count");
    }

    [TestMethod]
    [Timeout(5_000)]
    public async Task HandlerRunsPastTheTtl_ResponseIsSentWithAnUncancelledToken()
    {
        // Arrange
        var (distributor, _, cancelledAtCall) = CreateDistributorWithResponseSenderSpy();
        _handlerConfiguration.AddCommand<EndlessCommandHandler, TestCommand, TestResponse>();
        _dependencyInjector.CreateHandler<EndlessCommandHandler, TestCommand, TestResponse>().Returns(new EndlessCommandHandler());

        // Act
        var deliveryStatus = await distributor.DistributeAsync(CreateRequest(50), CancellationToken.None).ConfigureAwait(false);

        // Assert
        Assert.AreEqual(DeliveryStatus.Ack, deliveryStatus);
        Assert.IsFalse(cancelledAtCall(), "The response token was cancelled with the TTL.");
    }

    [TestMethod]
    [DataRow(null, true)]
    [DataRow(0, true)]
    [DataRow(60_000, true)]
    [DataRow(null, false)]
    [DataRow(60_000, false)]
    public async Task ResponsePublishFails_RequestIsRejected(int? ttl, bool cancelled)
    {
        // Arrange
        Exception failure = cancelled
            ? new OperationCanceledException("cancelled", new PublishFailedException("cancelled", PublishFailureReason.Unreachable, null))
            : new PublishFailedException("failed", PublishFailureReason.Unreachable, null);
        var (distributor, _, _) = CreateDistributorWithResponseSenderSpy(failure);
        _handlerConfiguration.AddCommand<BounceCommandHandler, TestCommand, TestResponse>();
        _dependencyInjector.CreateHandler<BounceCommandHandler, TestCommand, TestResponse>().Returns(new BounceCommandHandler());

        // Act
        var deliveryStatus = await distributor.DistributeAsync(CreateRequest(ttl), CancellationToken.None).ConfigureAwait(false);

        // Assert
        Assert.AreEqual(DeliveryStatus.Reject, deliveryStatus);
    }

    [TestMethod]
    [Timeout(5_000)]
    [DataRow(null)]
    [DataRow(0)]
    public async Task NoPositiveTtlAndTheConsumerCancelsTheHandler_ResponseIsStillSentWithinABound(int? ttl)
    {
        // Arrange
        var (distributor, responseToken, cancelledAtCall) = CreateDistributorWithResponseSenderSpy();
        _handlerConfiguration.AddCommand<EndlessCommandHandler, TestCommand, TestResponse>();
        _dependencyInjector.CreateHandler<EndlessCommandHandler, TestCommand, TestResponse>().Returns(new EndlessCommandHandler());
        using var consumerCts = new CancellationTokenSource();
        var distribute = distributor.DistributeAsync(CreateRequest(ttl), consumerCts.Token);
        await s_handlerStarted.Task.ConfigureAwait(false);

        // Act
        consumerCts.Cancel();
        await distribute.ConfigureAwait(false);

        // Assert
        Assert.IsFalse(cancelledAtCall(), "The response token was cancelled with the handler.");
        Assert.IsTrue(responseToken().CanBeCanceled, "The response publish has no bound.");
    }

    private (MessageDistributor Distributor, Func<CancellationToken> ResponseToken, Func<bool> CancelledAtCall) CreateDistributorWithResponseSenderSpy(
        Exception? failure = null)
    {
        var responseSender = Substitute.For<IResponseSender>();
        CancellationToken responseToken = default;
        var cancelledAtCall = false;
        responseSender.TrySendResponseAsync(
                Arg.Any<MiddlewareContext>(),
                Arg.Do<CancellationToken>(t =>
                {
                    responseToken = t;
                    cancelledAtCall = t.IsCancellationRequested;
                }))
            .Returns(failure is null ? Task.CompletedTask : Task.FromException(failure));
        var distributor = new MessageDistributor(
            _dependencyInjector,
            _handlerConfiguration,
            responseSender,
            TestLoggerFactory.CreateLogger<MessageDistributor>());

        return (distributor, () => responseToken, () => cancelledAtCall);
    }

    private CarrotMessage CreateRequest(int? ttl)
    {
        var header = new CarrotHeader
        {
            CalledMethod = typeof(TestCommand).FullName!,
            ReplyRoutingKey = "MyRoutingKey",
            MessageProperties = new MessageProperties { Ttl = ttl }
        };

        return new CarrotMessage(header, _carrotSerializer.Serialize(new TestCommand()));
    }

    public class TestCommand : ICommand<TestCommand, TestResponse, TestQueueEndPoint>
    {
        public Guid RequestRunId { get; set; }
    }

    public class TestResponse
    {
        // ReSharper disable once UnusedAutoPropertyAccessor.Global
        public Guid ResponseRunId { get; set; }
    }

    public sealed class BounceCommandHandler : CommandHandlerBase<TestCommand, TestResponse>
    {
        public override Task<IHandlerResult> HandleAsync(TestCommand command, ConsumerContext consumerContext, CancellationToken cancellationToken)
        {
            s_handledMessages.Add(command);

            return Ok(new TestResponse { ResponseRunId = command.RequestRunId }).AsTask();
        }
    }

    public sealed class ResponseHandler : ResponseHandlerBase<TestCommand, TestResponse>
    {
        public override Task<IHandlerResult> HandleAsync(
            CarrotResponse<TestCommand, TestResponse> carrotResponse,
            ConsumerContext consumerContext,
            CancellationToken cancellationToken)
        {
            s_handledMessages.Add(carrotResponse.Request!);

            return Ok().AsTask();
        }
    }

    public sealed class EndlessCommandHandler : CommandHandlerBase<TestCommand, TestResponse>
    {
        public override async Task<IHandlerResult> HandleAsync(
            TestCommand command,
            ConsumerContext consumerContext,
            CancellationToken cancellationToken)
        {
            s_handledMessages.Add(command);
            s_handlerStarted.TrySetResult(true);
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            }
            catch (TaskCanceledException)
            {
                return Error(CarrotStatusCode.GatewayTimeout);
            }

            return Ok(new TestResponse { ResponseRunId = command.RequestRunId });
        }
    }
}