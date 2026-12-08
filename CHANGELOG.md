# Changelog

All notable changes to the CarrotMQ packages are documented in this file.
The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## [Unreleased]

### Added
- `PublishFailedException` with a `Reason` (`PublishFailureReason.Unknown`, `PublishFailureReason.Unreachable`), so a
  caller can tell an unreachable broker from a failed message.
- `RetryLimitExceededException` derives from `PublishFailedException`; its `Reason` is the cause of the last attempt.

### Fixed
- The message TTL and the caller's `CancellationToken` are honoured while waiting for the first connection, the
  channel lock and a publisher-confirm slot.
- No connection within `InitialConnectionTimeout` throws `PublishFailedException` with `Reason = Unreachable`.
- A response not published within 30 s after the handler ended rejects the request instead of blocking the consumer;
  a failed response publish rejects it explicitly.
- Publisher confirms: after the RabbitMQ client recovers a channel by itself, or after a send fails mid-publish,
  confirms are matched to the right messages again. A message sent on a closed channel is republished once the
  channel is open, instead of using up its `RetryLimit` while the channel is closed.
- Closing the connection no longer hangs while the broker is unreachable: consumers still being started stop, and
  publishes waiting for a channel to reopen fail, and `IBrokerConnection.ConnectAsync` calls still waiting for the
  connection throw `ObjectDisposedException`.

### ⚠ Breaking changes
- A publish cancelled by its TTL or the caller's token throws `OperationCanceledException` with a
  `PublishFailedException` (and its `Reason`) as `InnerException`, from `ICarrotClient`, `ITransport` and
  `IPublisherChannel` alike. It no longer throws `TaskCanceledException`.
- A publish without publisher confirms on a channel known to be closed waits for it to reopen, until its TTL or
  `CancellationToken` ends the wait. A channel that closes while the message is being sent throws
  `PublishFailedException` (no longer RabbitMQ's `AlreadyClosedException`, which is now the `InnerException`).
- A publish waiting for its closed channel to reopen when the connection is closed throws
  `ObjectDisposedException`.
- Declaring, deleting, binding and checking queues and exchanges waits for a closed channel to reopen instead of
  throwing `AlreadyClosedException`.
- A request with a TTL ≤ 0 and no cancellable `CancellationToken` stops waiting for its reply after 5 s.
- `IResponseSender.TrySendResponseAsync(MiddlewareContext)` is now
  `TrySendResponseAsync(MiddlewareContext, CancellationToken)`; the token bounds the publish of the response, and a
  cancelled publish throws `OperationCanceledException`.
- A publish with publisher confirms that is still waiting for a `MaxConcurrentConfirms` slot or a confirm when its
  channel is disposed (e.g. at host shutdown) throws `ObjectDisposedException`; before, it waited until its TTL or
  `CancellationToken` ended it, or forever without either.

**Action:** replace `catch (TaskCanceledException)` with `catch (OperationCanceledException)` and
`catch (AlreadyClosedException)` with `catch (PublishFailedException)`; implementations of `IResponseSender` add the
`CancellationToken` parameter and publish within it; handle `ObjectDisposedException` where a publish can outlive the
host.
