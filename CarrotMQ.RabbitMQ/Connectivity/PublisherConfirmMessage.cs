using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CarrotMQ.Core.Protocol;
using RabbitMQ.Client;

namespace CarrotMQ.RabbitMQ.Connectivity;

/// <summary>
/// Represents a message to be published with publisher confirms.
/// </summary>
internal sealed class PublisherConfirmMessage
{
    public PublisherConfirmMessage(
        string messagePayload,
        CarrotHeader messageHeader,
        BasicProperties basicProperties,
        TaskCompletionSource<bool> taskCompletionSource,
        CancellationToken cancellationToken)
    {
        MessagePayload = messagePayload;
        MessageHeader = messageHeader;
        BasicProperties = basicProperties;
        CancellationToken = cancellationToken;
        CompletionSource = taskCompletionSource;

        Payload = Encoding.UTF8.GetBytes(messagePayload);
    }

    /// <summary>
    /// Number of republish attempts for the message.
    /// </summary>
    public int RepublishCount { get; set; } = 0;

    public DateTimeOffset PublishedAt { get; set; }

    /// <summary>
    /// When retrying ends for a message whose token cannot be cancelled; <c>null</c> when the token bounds it.
    /// </summary>
    public DateTimeOffset? RetryDeadline { get; set; }

    /// <summary>
    /// Byte array representing the payload of the message.
    /// </summary>
    public byte[] Payload { get; }

    public string MessagePayload { get; }

    public CarrotHeader MessageHeader { get; }

    public BasicProperties BasicProperties { get; }

    public CancellationToken CancellationToken { get; }

    /// <summary>
    /// Task completion source used to track the completion status of the publishing operation.
    /// </summary>
    public TaskCompletionSource<bool> CompletionSource { get; }

    public ulong SeqNo { get; set; }

    /// <summary>
    /// Why the last attempt failed; reported when the retry limit is exceeded.
    /// </summary>
    public PublishFailureReason LastFailureReason { get; set; }

    /// <summary>
    /// The transport's exception of the last failed attempt, if any.
    /// </summary>
    public Exception? LastFailure { get; set; }
}