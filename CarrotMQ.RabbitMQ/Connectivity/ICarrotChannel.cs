using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CarrotMQ.Core.Configuration;
using CarrotMQ.RabbitMQ.Configuration.Exchanges;
using CarrotMQ.RabbitMQ.Configuration.Queues;
using RabbitMQ.Client.Exceptions;

namespace CarrotMQ.RabbitMQ.Connectivity;

/// <summary>
/// The abstraction of the RabbitMQ channel.
/// <see href="https://www.rabbitmq.com/dotnet.html" />
/// </summary>
public interface ICarrotChannel : IAsyncDisposable
{
    /// <summary>
    /// True, if channel is open and available for use.
    /// </summary>
    bool IsOpen { get; }

    /// <summary>
    /// True, if channel is closed and not available for use.
    /// </summary>
    bool IsClosed { get; }

    /// <summary>
    /// Creates a queue. (idempotent)
    /// </summary>
    /// <param name="queueName">Name of the queue.</param>
    /// <param name="durable">If true, the queue will be durable.</param>
    /// <param name="exclusive">If true, the queue will be exclusive.</param>
    /// <param name="autoDelete">If true, the queue will be auto deleted.</param>
    /// <param name="arguments">Additional arguments (null = none).</param>
    /// <param name="cancellationToken">Cancels the wait for the channel lock and the broker call.</param>
    /// <exception cref="OperationInterruptedException">The broker closed the channel; <see cref="AlreadyClosedException" /> when it was already closed.</exception>
    /// <exception cref="ObjectDisposedException">The channel was disposed.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken" /> was cancelled.</exception>
    Task DeclareQueueAsync(string queueName, bool durable, bool exclusive, bool autoDelete, IDictionary<string, object?>? arguments = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates the queue if required and creates bindings with the given list.
    /// </summary>
    /// <param name="queueConfig">The queue to declare.</param>
    /// <param name="bindings">The bindings to create for the queue.</param>
    /// <param name="cancellationToken">Cancels the wait for the channel lock and the broker call.</param>
    /// <exception cref="OperationInterruptedException">The broker closed the channel; <see cref="AlreadyClosedException" /> when it was already closed.</exception>
    /// <exception cref="ObjectDisposedException">The channel was disposed.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken" /> was cancelled.</exception>
    Task ApplyConfigurations(QueueConfiguration queueConfig, IList<BindingConfiguration> bindings, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a queue.
    /// </summary>
    /// <param name="queueName">The name of the queue.</param>
    /// <param name="cancellationToken">Cancels the wait for the channel lock and the broker call.</param>
    /// <exception cref="OperationInterruptedException">The broker closed the channel; <see cref="AlreadyClosedException" /> when it was already closed.</exception>
    /// <exception cref="ObjectDisposedException">The channel was disposed.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken" /> was cancelled.</exception>
    Task DeleteQueueAsync(string queueName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates an exchange. (idempotent)
    /// </summary>
    /// <param name="exchangeName">Name of the exchange.</param>
    /// <param name="exchangeType">Type of the exchange.</param>
    /// <param name="durable">
    /// If true, the exchange will be marked as durable. Durable exchanges remain active when a server
    /// restarts. Non­durable exchanges(transient exchanges) are purged when a server restarts.
    /// </param>
    /// <param name="autoDelete">If true, the exchange will be auto deleted one it is unused (no open channels, bindings).</param>
    /// <param name="arguments">Additional arguments (null = none).</param>
    /// <param name="cancellationToken">Cancels the wait for the channel lock and the broker call.</param>
    /// <exception cref="OperationInterruptedException">The broker closed the channel; <see cref="AlreadyClosedException" /> when it was already closed.</exception>
    /// <exception cref="ObjectDisposedException">The channel was disposed.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken" /> was cancelled.</exception>
    Task DeclareExchangeAsync(
        string exchangeName,
        string exchangeType,
        bool durable,
        bool autoDelete,
        IDictionary<string, object?>? arguments = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates all exchanges with the given list.
    /// </summary>
    /// <param name="exchangeCollection">The exchanges to declare.</param>
    /// <param name="cancellationToken">Cancels the wait for the channel lock and the broker call.</param>
    /// <exception cref="OperationInterruptedException">The broker closed the channel; <see cref="AlreadyClosedException" /> when it was already closed.</exception>
    /// <exception cref="ObjectDisposedException">The channel was disposed.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken" /> was cancelled.</exception>
    Task DeclareExchangesAsync(ExchangeCollection exchangeCollection, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes an exchange.
    /// </summary>
    /// <param name="exchangeName">Name of the exchange to delete</param>
    /// <param name="ifUnused">Delete only if unused</param>
    /// <param name="cancellationToken">Cancels the wait for the channel lock and the broker call.</param>
    /// <exception cref="OperationInterruptedException">The broker closed the channel; <see cref="AlreadyClosedException" /> when it was already closed.</exception>
    /// <exception cref="ObjectDisposedException">The channel was disposed.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken" /> was cancelled.</exception>
    Task DeleteExchangeAsync(string exchangeName, bool ifUnused = false, CancellationToken cancellationToken = default);

    /// <summary>
    /// Binds a queue to an exchange under a given routingKey.
    /// </summary>
    /// <param name="queueName">The name of the queue.</param>
    /// <param name="exchange">The name of the exchange.</param>
    /// <param name="routingKey">The routing key.</param>
    /// <param name="arguments">Additional AMQP arguments.</param>
    /// <param name="cancellationToken">Cancels the wait for the channel lock and the broker call.</param>
    /// <exception cref="OperationInterruptedException">The broker closed the channel; <see cref="AlreadyClosedException" /> when it was already closed.</exception>
    /// <exception cref="ObjectDisposedException">The channel was disposed.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken" /> was cancelled.</exception>
    Task BindQueueAsync(string queueName, string exchange, string routingKey, IDictionary<string, object?>? arguments = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Checks if a queue exists.
    /// </summary>
    /// <param name="queueName">The name of the queue.</param>
    /// <returns>True, if the queue exists on the broker, otherwise false.</returns>
    /// <param name="cancellationToken">Cancels the wait for the channel lock and the broker call.</param>
    /// <exception cref="OperationInterruptedException">The broker closed the channel; <see cref="AlreadyClosedException" /> when it was already closed.</exception>
    /// <exception cref="ObjectDisposedException">The channel was disposed.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken" /> was cancelled.</exception>
    Task<bool> CheckQueueAsync(string queueName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Checks if an exchange exists.
    /// </summary>
    /// <param name="exchangeName">The name of the exchange.</param>
    /// <returns>True, if the exchange exists on the broker, otherwise false.</returns>
    /// <param name="cancellationToken">Cancels the wait for the channel lock and the broker call.</param>
    /// <exception cref="OperationInterruptedException">The broker closed the channel; <see cref="AlreadyClosedException" /> when it was already closed.</exception>
    /// <exception cref="ObjectDisposedException">The channel was disposed.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken" /> was cancelled.</exception>
    Task<bool> CheckExchangeAsync(string exchangeName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Event that occurs when a transport error is received on the channel.
    /// </summary>
    public event EventHandler<TransportErrorReceivedEventArgs>? TransportErrorReceived;
}