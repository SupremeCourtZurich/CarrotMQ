using NSubstitute;

namespace CarrotMQ.Core.Test;

[TestClass]
public class CarrotServiceTests
{
    // A start waits as long as the broker is unreachable; the host's stop must end it.
    [TestMethod]
    [Timeout(10_000)]
    public async Task StartStillWaiting_StopAsync_CancelsTheStart()
    {
        // Arrange
        var consumerManager = Substitute.For<ICarrotConsumerManager>();
        consumerManager.StartConsumingAsync(Arg.Any<CancellationToken>())
            .Returns(ci => Task.Delay(Timeout.Infinite, ci.Arg<CancellationToken>()));
        using var service = new CarrotService(consumerManager);
        await service.StartAsync(CancellationToken.None).ConfigureAwait(false);

        // Act
        var stopping = service.StopAsync(CancellationToken.None);

        // Assert
        var finished = await Task.WhenAny(stopping, Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false);
        Assert.AreSame(stopping, finished, "StopAsync must not wait for a start that cannot finish.");
    }
}
