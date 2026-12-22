using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CarrotMQ.Core.Protocol;
using CarrotMQ.RabbitMQ.Serialization;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace CarrotMQ.RabbitMQ.Connectivity;

/// <inheritdoc cref="IPublisherChannel" />
internal class PublisherChannel : CarrotChannel, IPublisherChannel
{
    protected PublisherChannel(
        IConnection connection,
        TimeSpan networkRecoveryInterval,
        IProtocolSerializer protocolSerializer,
        ILoggerFactory loggerFactory)
        : base(connection, networkRecoveryInterval, protocolSerializer, loggerFactory)
    {
    }

    /// <inheritdoc />
    public virtual async Task PublishAsync(CarrotMessage message, CancellationToken token)
    {
        try
        {
            // A channel known to be closed is never handed a publish: the client might send it after its close-ok.
            using (await LockOpenChannelAsync(token).ConfigureAwait(false))
            {
                await PublishOnOpenChannelAsync(message, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException ex) when (token.IsCancellationRequested)
        {
            throw PublishFailure.Cancelled(message.Header, PublishFailure.ReasonAtCancellation(Connection, IsOpen, LastShutdownReason, PublishFailureReason.Unknown), ex, token);
        }
        catch (AlreadyClosedException ex)
        {
            throw PublishFailure.Closed(message.Header, Connection, ex);
        }
    }

    private async Task PublishOnOpenChannelAsync(CarrotMessage message, CancellationToken token)
    {
        var basicProperties = CreateBasicProperties(message.Header);
        string payload = ProtocolSerializer.Serialize(message, basicProperties);

        await Channel!.BasicPublishAsync(
                message.Header.Exchange,
                message.Header.RoutingKey,
                false,
                basicProperties,
                Encoding.UTF8.GetBytes(payload),
                token)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Creates a new instance of the <see cref="IPublisherChannel" /> interface.
    /// </summary>
    /// <param name="connection">The broker connection associated with the channel.</param>
    /// <param name="networkRecoveryInterval"></param>
    /// <param name="protocolSerializer">The serializer for <see cref="CarrotMessage" />.</param>
    /// <param name="loggerFactory">The logger factory used to create loggers.</param>
    /// <returns>A new instance of the <see cref="IPublisherChannel" />.</returns>
    public new static async Task<IPublisherChannel> CreateAsync(
        IConnection connection,
        TimeSpan networkRecoveryInterval,
        IProtocolSerializer protocolSerializer,
        ILoggerFactory loggerFactory)
    {
        var channel = new PublisherChannel(connection, networkRecoveryInterval, protocolSerializer, loggerFactory);
        await channel.CreateChannelAsync().ConfigureAwait(false);

        return channel;
    }

    protected virtual BasicProperties CreateBasicProperties(CarrotHeader header)
    {
        var unixTime = DateTimeOffset.Now.ToUnixTimeSeconds();

        var basicProperties = new BasicProperties
        {
            ContentType = "application/json",
            Persistent = header.MessageProperties.Persistent,
            Priority = header.MessageProperties.Priority,
            CorrelationId = header.CorrelationId?.ToString(),
            Expiration = header.MessageProperties.Ttl >= 0 ? header.MessageProperties.Ttl.ToString() : null,
            MessageId = header.MessageId.ToString(),
            Timestamp = new AmqpTimestamp(unixTime),
            Type = nameof(CarrotMessage),
            AppId = header.ServiceInstanceId.ToString(),
            Headers = CreateTraceHeaders(header)
        };

        return basicProperties;
    }

    // Copies the body's trace context to the AMQP headers for consumers that do not read the CarrotMQ body.
    private static Dictionary<string, object?>? CreateTraceHeaders(CarrotHeader header)
    {
        Dictionary<string, object?>? headers = null;
        Add("traceparent", header.TraceParent);
        Add("tracestate", header.TraceState);
        Add("baggage", header.Baggage);

        return headers;

        void Add(string key, string? value)
        {
            if (string.IsNullOrEmpty(value)) return;

            headers ??= new Dictionary<string, object?>(StringComparer.Ordinal);
            headers[key] = value;
        }
    }
}