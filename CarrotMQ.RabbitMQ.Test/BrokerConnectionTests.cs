using CarrotMQ.RabbitMQ.Configuration;
using CarrotMQ.RabbitMQ.Connectivity;
using CarrotMQ.RabbitMQ.Serialization;
using CarrotMQ.RabbitMQ.Test.Helper;
using Microsoft.Extensions.Options;
using NSubstitute;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace CarrotMQ.RabbitMQ.Test;

[TestClass]
public class BrokerConnectionTests
{
    private readonly BrokerConnection _brokerConnection = CreateBrokerConnectionWithAConnectionThatNeverOpens();

    [TestCleanup]
    public async Task Cleanup()
    {
        await Task.WhenAny(_brokerConnection.DisposeAsync().AsTask(), Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false);
    }

    // GetPublisherChannelAsync holds the lock CloseAsync takes while it waits for the connection to open.
    [TestMethod]
    [Timeout(15_000)]
    public async Task ConnectionRecovering_CloseAsync_Completes()
    {
        // Arrange
        var getChannel = _brokerConnection.GetPublisherChannelAsync();

        try
        {
            // Act
            var closing = _brokerConnection.CloseAsync();

            // Assert
            var finished = await Task.WhenAny(closing, Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false);
            Assert.AreSame(closing, finished, "CloseAsync must not wait for a connection that is recovering.");
        }
        finally
        {
            await Task.WhenAny(getChannel, Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false);
        }
    }

    [TestMethod]
    [Timeout(15_000)]
    public async Task ConnectionRecovering_CloseAsync_WaitingConnectFails()
    {
        // Arrange
        var connecting = _brokerConnection.ConnectAsync();

        // Act
        await _brokerConnection.CloseAsync().ConfigureAwait(false);

        // Assert
        var finished = await Task.WhenAny(connecting, Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false);
        Assert.AreSame(connecting, finished, "ConnectAsync must stop waiting once the connection is closed.");
        await Assert.ThrowsAsync<ObjectDisposedException>(() => connecting).ConfigureAwait(false);
    }

    // The first connect retries under the lock CloseAsync takes; the initial connection timeout is infinite by default.
    [TestMethod]
    [Timeout(15_000)]
    public async Task BrokerUnreachableOnFirstConnect_CloseAsync_WaitingConnectFails()
    {
        // Arrange
        var brokerConnection = CreateBrokerConnection(
            _ => Task.FromException<IConnection>(new BrokerUnreachableException(new InvalidOperationException("broker down"))));
        var connecting = brokerConnection.ConnectAsync();

        try
        {
            // Act
            var closing = brokerConnection.CloseAsync();

            // Assert
            await Task.WhenAny(Task.WhenAll(closing, connecting), Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false);
            Assert.IsTrue(closing.IsCompleted, "CloseAsync must not wait for a broker that stays unreachable.");
            Assert.IsTrue(connecting.IsCompleted, "ConnectAsync must stop retrying once the connection is closed.");
            await Assert.ThrowsAsync<ObjectDisposedException>(() => connecting).ConfigureAwait(false);
        }
        finally
        {
            await Task.WhenAny(brokerConnection.DisposeAsync().AsTask(), Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false);
        }
    }

    private static BrokerConnection CreateBrokerConnectionWithAConnectionThatNeverOpens()
    {
        var connection = Substitute.For<IConnection>();
        connection.IsOpen.Returns(false);

        return CreateBrokerConnection(_ => Task.FromResult(connection));
    }

    private static BrokerConnection CreateBrokerConnection(Func<CancellationToken, Task<IConnection>> createConnectionAsync)
    {
        return new BrokerConnection(
            Options.Create(new BrokerConnectionOptions()),
            Substitute.For<IEndpointResolver>(),
            new ProtocolSerializer(),
            TestLoggerFactory.CreateLogger<BrokerConnection>(),
            TestLoggerFactory.Instance,
            createConnectionAsync);
    }
}
