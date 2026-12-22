# Changelog

All notable changes to the CarrotMQ packages are documented in this file.
The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## [Unreleased]

### Added
- `PublishFailedException` with a `Reason` (`PublishFailureReason.Unknown`, `PublishFailureReason.Unreachable`), so a
  caller can tell an unreachable broker from a failed message.
- `RetryLimitExceededException` derives from `PublishFailedException`; its `Reason` is the cause of the last attempt.
- `CarrotHeader.TraceParent` and `CarrotHeader.TraceState` carry the sender's W3C trace context, sampling decision
  included. They are stamped when the message is built, so a message published later keeps the request's context.
- W3C baggage propagation: `CarrotHeader.Baggage` carries the union of `Activity.Baggage` and
  `OpenTelemetry.Baggage.Current`, which the consumer restores into both for its handler. It is stamped when the
  message is built (empty without baggage), so a message published later does not pick up the publisher's baggage;
  only a header that was never stamped is filled at publish. It is turned off with
  `CarrotTracingOptions.PropagateBaggage = false`.
- `traceparent`, `tracestate` and `baggage` are written to the AMQP message headers for consumers that are not CarrotMQ.
- `CarrotMQ.Core` depends on `OpenTelemetry.Api` (1.15.3).

### Deprecated
- `CarrotHeader.TraceId` and `CarrotHeader.SpanId`: use `TraceParent`. They are still sent and read, so peers on
  older versions keep their trace continuity; they leave the public API in the next major version.

### Fixed
- Producer and consumer spans follow the sender's sampling decision; the consumer no longer forces the parent to
  *sampled*. A host with ratio sampling now sees fewer CarrotMQ spans, as unsampled requests stay unsampled.
- An unhandled exception while consuming is logged inside the consumer span and the message's log scope, with the
  real message id (previously `Guid.Empty`), and marks the span `Error`.
- A message with a malformed trace id is consumed under a new trace instead of being rejected.
- A message published without a sampled producer span carries the ambient trace context instead of none.
- A message sent under a non-W3C (hierarchical) activity carries no trace context instead of all-zero ids. .NET
  Framework uses hierarchical ids unless the OpenTelemetry SDK or the host switches to W3C.
- The message TTL and the caller's `CancellationToken` are honoured while waiting for the first connection, the
  channel lock and a publisher-confirm slot.
- No connection within `InitialConnectionTimeout` throws `PublishFailedException` with `Reason = Unreachable`.
- A response not published within 30 s after the handler ended rejects the request instead of blocking the consumer;
  a failed response publish rejects it explicitly.
- Publisher confirms: after the RabbitMQ client recovers a channel by itself, or after a send fails mid-publish,
  confirms are matched to the right messages again. A message sent on a closed channel is republished once the
  channel is open, instead of using up its `RetryLimit` while the channel is closed.
- Closing the connection no longer hangs while the broker is unreachable: consumers still being started stop,
  publishes with confirms waiting for a channel to reopen fail, and `IBrokerConnection.ConnectAsync` calls still
  waiting for the connection throw `ObjectDisposedException`.
- Stopping the host no longer waits for its `ShutdownTimeout` while the consumers are still being started; the
  consumers that had already started are stopped.

### Security
- The `netstandard2.0` builds depend on `System.Text.Json` 11.0.1 (was 11.0.0), which fixes the denial-of-service
  vulnerability CVE-2026-128145 (GHSA-jhxf-6qff-p2jg). The `Microsoft.Extensions.*` dependencies move to 11.0.1 and,
  on `net8.0`/`net9.0`, to 10.0.16.

### ⚠ Breaking changes
- A publish cancelled by its TTL or the caller's token throws `OperationCanceledException` with a
  `PublishFailedException` (and its `Reason`) as `InnerException`, from `ICarrotClient`, `ITransport` and
  `IPublisherChannel` alike. It no longer throws `TaskCanceledException`.
- A publish without publisher confirms on a closed channel throws `PublishFailedException` (no longer RabbitMQ's
  `AlreadyClosedException`, which is now the `InnerException`).
- A publish without publisher confirms, or a declare, delete, bind or check call on `ICarrotChannel`, on a channel
  known to be closed fails at once (`PublishFailedException` or `AlreadyClosedException`) instead of waiting while
  CarrotMQ reopens the channel; a check right after another check returned `false` can throw `AlreadyClosedException`.
- A publish with publisher confirms whose `CancellationToken` cannot be cancelled (no TTL, no token) stops retrying
  after (`RetryLimit` + 1) × (`RetryIntervalInMs` + `RepublishEvaluationIntervalInMs`) ms, about 111 s by default,
  time with the channel closed included, and throws `RetryLimitExceededException`; before, it waited for a closed
  channel to reopen without limit.
- A publish with publisher confirms waiting for its closed channel to reopen when the connection is closed throws
  `ObjectDisposedException`.
- The `ICarrotChannel` methods `DeclareQueueAsync`, `ApplyConfigurations`, `DeleteQueueAsync`, `DeclareExchangeAsync`,
  `DeclareExchangesAsync`, `DeleteExchangeAsync`, `BindQueueAsync`, `CheckQueueAsync` and `CheckExchangeAsync` take an
  optional `CancellationToken`; it cancels the wait for the channel lock and the broker call.
- `ICarrotConsumerManager.StartConsumingAsync` takes an optional `CancellationToken`; `CarrotService` passes the host's
  stopping token.
- A request with a TTL ≤ 0 and no cancellable `CancellationToken` stops waiting for its reply after 5 s.
- `IResponseSender.TrySendResponseAsync(MiddlewareContext)` is now
  `TrySendResponseAsync(MiddlewareContext, CancellationToken)`; the token bounds the publish of the response, and a
  cancelled publish throws `OperationCanceledException`.
- A publish with publisher confirms that is still waiting for a `MaxConcurrentConfirms` slot or a confirm when its
  channel is disposed (e.g. at host shutdown) throws `ObjectDisposedException`; before, it waited until its TTL or
  `CancellationToken` ended it, or forever without either.
- `CarrotMQ.RabbitMQ` no longer depends on `Microsoft.Extensions.Hosting` (only on
  `Microsoft.Extensions.Options.ConfigurationExtensions`), which removes the host's configuration, logging and file
  provider packages from the dependency graph. Apps that used `Host.CreateApplicationBuilder`, `LoggerFactory` and the
  like only through CarrotMQ must reference `Microsoft.Extensions.Hosting` themselves.
- Baggage is propagated by default: the sender's `Activity.Baggage` and `OpenTelemetry.Baggage.Current` are written
  into every message and its AMQP headers (so into the broker and dead-letter queues), and the consumer replaces
  `Baggage.Current` with the message's baggage while the handler runs. `CarrotActivityFactory.CreateConsumerActivity`
  does the replacing, emptying `Baggage.Current` when the header has no baggage; direct callers restore the previous
  value when the message is done.
- Producer and consumer spans follow the sender's sampling decision: with a parent-based ratio sampler, CarrotMQ spans
  of unsampled requests are no longer recorded.

**Action:** replace `catch (TaskCanceledException)` with `catch (OperationCanceledException)` and
`catch (AlreadyClosedException)` with `catch (PublishFailedException)`; implementations of `IResponseSender` add the
`CancellationToken` parameter and publish within it; handle `ObjectDisposedException` where a publish can outlive the
host; recompile against the new `ICarrotChannel` and `ICarrotConsumerManager` signatures (implementations add the
`CancellationToken` parameter); pass a TTL or token to confirm publishes that must outlast the retry time; retry
topology calls and publishes without confirms that may run while a channel is being reopened; apps that fail to build
after the update add a `Microsoft.Extensions.Hosting` package reference; apps that keep secrets or personal data in
baggage set `CarrotTracingOptions.PropagateBaggage = false`.
