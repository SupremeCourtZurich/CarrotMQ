using NSubstitute;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;
using ShutdownAsyncEventHandler = RabbitMQ.Client.Events.AsyncEventHandler<RabbitMQ.Client.Events.ShutdownEventArgs>;

namespace CarrotMQ.RabbitMQ.Test.Helper;

internal static class UnreachableBroker
{
    // Opens the channel, then loses the connection; create it with a long recovery interval to keep it closed.
    public static async Task<TChannel> CreateChannelAsync<TChannel>(Func<IConnection, Task<TChannel>> create)
    {
        var rabbitChannel = Substitute.For<IChannel>();
        rabbitChannel.IsOpen.Returns(true);
        var connection = Substitute.For<IConnection>();
        connection.IsOpen.Returns(true);
        connection.CreateChannelAsync(Arg.Any<CreateChannelOptions>(), Arg.Any<CancellationToken>()).Returns(_ => Task.FromResult(rabbitChannel));
        var channel = await create(connection).ConfigureAwait(false);

        connection.IsOpen.Returns(false);
        rabbitChannel.IsOpen.Returns(false);
        connection.CreateChannelAsync(Arg.Any<CreateChannelOptions>(), Arg.Any<CancellationToken>())
            .Returns<IChannel>(_ => throw new BrokerUnreachableException(new InvalidOperationException("broker down")));
        rabbitChannel.ChannelShutdownAsync += Raise.Event<ShutdownAsyncEventHandler>(null, new ShutdownEventArgs(ShutdownInitiator.Library, 541, "Unexpected"));

        return channel;
    }
}
