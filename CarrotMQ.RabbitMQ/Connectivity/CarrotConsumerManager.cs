using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CarrotMQ.Core;
using CarrotMQ.Core.Common;
using CarrotMQ.Core.Configuration;
using CarrotMQ.Core.MessageProcessing;
using CarrotMQ.Core.Telemetry;
using CarrotMQ.RabbitMQ.Configuration.Exchanges;
using CarrotMQ.RabbitMQ.Configuration.Queues;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CarrotMQ.RabbitMQ.Connectivity;

internal class CarrotConsumerManager : ICarrotConsumerManager
{
    private readonly BindingCollection _bindingCollection;
    private readonly IBrokerConnection _brokerConnection;
    private readonly ICarrotMetricsRecorder _carrotMetricsRecorder;
    private readonly IOptions<CarrotTracingOptions> _carrotTracingOptions;
    private readonly AsyncLock _consumerLock = new();
    private readonly List<CarrotConsumer> _consumers = new();
    private readonly ExchangeCollection _exchangeCollection;
    private readonly ILogger<CarrotConsumerManager> _logger;
    private readonly ILoggerFactory _loggerFactory;
    private readonly IMessageDistributor _messageDistributor;

    private readonly QueueCollection _queueCollection;
    private CancellationTokenSource? _starting;

    public CarrotConsumerManager(
        BindingCollection bindingCollection,
        ExchangeCollection exchangeCollection,
        QueueCollection queueCollection,
        IMessageDistributor messageDistributor,
        IBrokerConnection brokerConnection,
        ICarrotMetricsRecorder carrotMetricsRecorder,
        IRoutingKeyResolver routingKeyResolver,
        IOptions<CarrotTracingOptions> carrotTracingOptions,
        ILoggerFactory loggerFactory)
    {
        _bindingCollection = bindingCollection;
        _exchangeCollection = exchangeCollection;
        _queueCollection = queueCollection;
        _messageDistributor = messageDistributor;
        _brokerConnection = brokerConnection;
        _carrotMetricsRecorder = carrotMetricsRecorder;
        _carrotTracingOptions = carrotTracingOptions;
        _loggerFactory = loggerFactory;
        _logger = loggerFactory.CreateLogger<CarrotConsumerManager>();

        _bindingCollection.ResolveRoutingKeys(routingKeyResolver);
        _brokerConnection.ConnectionClosing += ConnectionClosing;
    }

    private async Task ConnectionClosing(object sender, EventArgs e)
    {
        // A start waiting for a closed channel holds the lock StopConsumingAsync needs.
        CancelStart();
        await StopConsumingAsync().ConfigureAwait(false);
    }

    private void CancelStart()
    {
        try
        {
            Volatile.Read(ref _starting)?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The start has just ended.
        }
    }

    /// <inheritdoc />
    /// <exception cref="OperationCanceledException">The connection started closing before the consumers were started.</exception>
    public async Task StartConsumingAsync()
    {
        using var lockInstance = await _consumerLock.LockAsync().ConfigureAwait(false);

        if (_consumers.Count > 0) return;

        using var starting = new CancellationTokenSource();
        Volatile.Write(ref _starting, starting);
        try
        {
            await StartConsumersAsync(starting.Token).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref _starting, null);
        }
    }

    private async Task StartConsumersAsync(CancellationToken token)
    {
        _logger.LogDebug("Starting consumers...");

        var publisherChannel = await CancellableWait.WaitAsync(_brokerConnection.GetPublisherChannelAsync(), token).ConfigureAwait(false);
        await CancellableWait.WaitAsync(publisherChannel.DeclareExchangesAsync(_exchangeCollection), token).ConfigureAwait(false);

        foreach (var queueConsumerConfig in _queueCollection.GetQueueConfigurations())
        {
            var bindingsForCurrentQueue = _bindingCollection.GetBindingsForQueue(queueConsumerConfig.QueueName);

            if (queueConsumerConfig.ConsumerConfiguration != null)
            {
                var carrotConsumer = new CarrotConsumer(
                    queueConsumerConfig,
                    bindingsForCurrentQueue,
                    _messageDistributor,
                    _brokerConnection,
                    _loggerFactory.CreateLogger<CarrotConsumer>(),
                    _carrotMetricsRecorder,
                    _carrotTracingOptions);
                _consumers.Add(carrotConsumer);

                await CancellableWait.WaitAsync(carrotConsumer.InitializeAsync(), token).ConfigureAwait(false);
            }
            else
            {
                await CancellableWait.WaitAsync(publisherChannel.ApplyConfigurations(queueConsumerConfig, bindingsForCurrentQueue), token)
                    .ConfigureAwait(false);
            }
        }

        _logger.LogDebug("Consumers started.");
    }

    public async Task StopConsumingAsync()
    {
        using var lockInstance = await _consumerLock.LockAsync().ConfigureAwait(false);

        if (_consumers.Count == 0)
        {
            return;
        }

        _logger.LogDebug("Stopping consumers...");

        foreach (var carrotConsumer in _consumers)
        {
            await carrotConsumer.DisposeAsync().ConfigureAwait(false);
        }

        _consumers.Clear();
        _logger.LogDebug("Consumers stopped.");
    }
}