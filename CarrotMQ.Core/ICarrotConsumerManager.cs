using System;
using System.Threading;
using System.Threading.Tasks;

namespace CarrotMQ.Core;

///
public interface ICarrotConsumerManager
{
    /// <summary>
    /// Starts all consumers.
    /// Note: This method may throw exceptions from underlying system or library code (serializers or transport specific
    /// implementations).
    /// </summary>
    /// <param name="cancellationToken">Stops a start that is still waiting, for example for an unreachable broker.</param>
    /// <exception cref="OperationCanceledException">
    /// <paramref name="cancellationToken" /> was cancelled, or the connection started closing, before the consumers were
    /// started.
    /// </exception>
    Task StartConsumingAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Stops all consumers.
    /// Note: This method may throw exceptions from underlying system or library code (serializers or transport specific
    /// implementations).
    /// </summary>
    Task StopConsumingAsync();
}