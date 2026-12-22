# OpenTelemetry Integration

CarrotMQ has built-in support for OpenTelemetry. It emits both **distributed traces** (via `Activity`) and **metrics** (via `Meter`) using the standard OpenTelemetry .NET API, with no additional packages required beyond the standard OpenTelemetry SDK.

---

## Built-in Instrumentation

| Signal | Name | Constant |
|---|---|---|
| Metrics | `CarrotMQ.Meter` | `Names.CarrotMeterName` |
| Traces | `CarrotMQ.ActivitySource` | `Names.CarrotActivitySourceName` |

Both constants are defined in `CarrotMQ.Core.Telemetry.Names`.

CarrotMQ automatically creates spans for publishing and consuming messages, and records metrics such as message counts and processing durations.

---

## Setup

Add OpenTelemetry to your host alongside CarrotMQ. Register the CarrotMQ meter and activity source so the SDK collects them:

```csharp
using CarrotMQ.Core.Telemetry;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

appBuilder.Services.AddOpenTelemetry()
    .ConfigureResource(r => r.AddService("MyService"))
    .WithMetrics(metrics =>
    {
        metrics.AddMeter(Names.CarrotMeterName);
        metrics.AddRuntimeInstrumentation();
        // Export to OTLP, Prometheus, etc.
    })
    .WithTracing(tracing =>
    {
        tracing.AddSource(Names.CarrotActivitySourceName);
        // Export to Jaeger, Zipkin, OTLP, etc.
    })
    .UseOtlpExporter(); // or your preferred exporter
```
---

## Tracing Customisation via CarrotTracingOptions

You can enrich CarrotMQ spans with additional tags or baggage using `CarrotTracingOptions`.

### Configuration in Code

```csharp
builder.ConfigureTracing(configureOptions: options =>
{
    options.EnrichPublishActivityWithHeader = (activity, header) =>
    {
        activity.SetTag("tenant.id", header.CustomHeader?.GetValueOrDefault("X-Tenant-Id"));
    };

    options.EnrichConsumeActivityWithHeader = (activity, header) =>
    {
        activity.SetTag("tenant.id", header.CustomHeader?.GetValueOrDefault("X-Tenant-Id"));
    };
});
```

## Enrichment Hooks

| Hook | Signature | Description |
|---|---|---|
| `EnrichPublishActivityWithHeader` | `Action<Activity, CarrotHeader>` | Called when a publish span is started. Add tags or baggage derived from the outgoing message header. |
| `EnrichConsumeActivityWithHeader` | `Action<Activity, CarrotHeader>` | Called when a consume span is started. Add tags or baggage derived from the incoming message header. |

### The CarrotHeader Object

The `CarrotHeader` passed to both hooks exposes:

| Property | Description |
|---|---|
| `ServiceName` | Name of the service that originally published the message. |
| `InitialUserName` | Identity of the user associated with the originating request. |
| `InitialServiceName` | Name of the service that initiated the original request chain. |
| `CustomHeader` | `IDictionary<string, string>?` — arbitrary key/value pairs set via `Context.CustomHeader` at publish time. May be `null` if no custom headers were set. |

### Example: Propagating a Tenant ID

```csharp
builder.ConfigureTracing(configureOptions: options =>
{
    options.EnrichPublishActivityWithHeader = (activity, header) =>
    {
        activity.SetTag("tenant.id", header.CustomHeader?.GetValueOrDefault("X-Tenant-Id"));
    };
});
```

Set the custom header when publishing:

```csharp
// Pass a context with the custom header when publishing
await carrotClient.PublishAsync(
    myEvent,
    context: new Context(customHeader: new Dictionary<string, string>
    {
        ["X-Tenant-Id"] = tenantId
    }));
```

---

## Trace Flow Diagram

```plantuml
@startuml
participant "Publisher\n(Service A)" as pub
participant "RabbitMQ\nBroker" as broker
participant "Consumer\n(Service B)" as con

pub -> broker : PublishAsync()\n[Span: publish]
note right of pub : EnrichPublishActivityWithHeader\ncalled here

broker -> con : Deliver message
con -> con : HandleAsync()\n[Span: consume]
note right of con : EnrichConsumeActivityWithHeader\ncalled here
@enduml
```

---

## Meter Instruments Reference

All instruments are published under the meter named `CarrotMQ.Meter` (`Names.CarrotMeterName`).

### Metrics

| Instrument Name | Type | Unit | Description | Tags |
|---|---|---|---|---|
| `carrotmq-request-duration-ms` | `Histogram<double>` | milliseconds | Distribution of message processing durations from delivery to final acknowledgement. | — |
| `carrotmq-active-requests-counter` | `UpDownCounter<long>` | count | Number of messages currently being processed. Incremented when processing starts, decremented when it ends. | — |
| `carrotmq-request-counter` | `Counter<long>` | count | Total number of messages received and dispatched to a handler. | `CalledMethod` |
| `carrotmq-response-counter` | `Counter<long>` | count | Total number of responses sent back to callers. | `CalledMethod`, `StatusCode` |
| `carrotmq-message-delivery-counter` | `Counter<long>` | count | Total number of messages acknowledged, rejected, or retried. | `DeliveryStatus` |

### Activity (Span) Names and Tags

All spans belong to the activity source named `CarrotMQ.ActivitySource` (`Names.CarrotActivitySourceName`).

| Scenario | Activity Kind | Activity Name | Tags Set |
|---|---|---|---|
| Publishing a message | `ActivityKind.Producer` | `header.CalledMethod` (the message type key) | `carrotmq.service_name`, `carrotmq.v_host` |
| Consuming a message | `ActivityKind.Consumer` | `header.CalledMethod` (the message type key) | `carrotmq.remote_service_name`, `carrotmq.service_name`, `carrotmq.v_host` |

The consumer span is marked `Error` and records the exception when message processing throws an unhandled exception.

### Trace Context and Baggage Propagation

Each message carries the sender's context in the `CarrotHeader` embedded in its body, so traces continue across
service boundaries without any additional configuration:

| Header property | Content |
|---|---|
| `TraceParent` | W3C [`traceparent`](https://www.w3.org/TR/trace-context/#traceparent-header) of the sending span, including its sampling decision |
| `TraceState` | W3C [`tracestate`](https://www.w3.org/TR/trace-context/#tracestate-header) of the sending span |
| `Baggage` | W3C [`baggage`](https://www.w3.org/TR/baggage/) of the sender |
| `TraceId`, `SpanId` | Deprecated. Still sent and read, so producers and consumers on older CarrotMQ versions stay connected |

- **Sampling.** Producer and consumer spans are parented to the sender's context and follow its sampling decision:
  with a parent-based sampler, a request that was not sampled stays unsampled downstream.
- **When the context is captured.** It is stamped when the message is built, from `Activity.Current`, so a message
  published later (for example from an outbox) keeps the context of the request that created it. On publish, the
  producer span replaces it with its own context.
- **Baggage.** On send, CarrotMQ collects the entries of `Activity.Current` (`Activity.Baggage`) and of
  `OpenTelemetry.Baggage.Current`; on a key conflict the OpenTelemetry value wins. On consume, the baggage is added to
  the consumer span and set as `Baggage.Current` for the handler, so instrumented outgoing calls (for example
  `HttpClient`) forward it. Set `CarrotTracingOptions.PropagateBaggage` to `false` to turn it off.
  Baggage reaches every consumer and is stored with the message in the broker and in dead-letter queues, so it must
  not contain secrets.
  Each consumed message gets its own baggage, also when messages are processed concurrently
  (`ConsumerDispatchConcurrency` > 1); the handler's baggage does not leak to other messages or to the host.
  A message is stamped with the baggage of the flow that builds it, also when it is published later, for example from
  an outbox; a message built without baggage is stamped with an empty value and stays without baggage. Only a header
  that was never stamped (built by hand, or stored by a CarrotMQ version without baggage support) picks up the
  baggage of the publishing flow.
- **Legacy activity ids.** Only W3C activities are propagated. Under a hierarchical (`Request-Id`) activity, which has
  no W3C trace id, a message carries no trace context and the consumer starts a new trace. .NET Framework uses
  hierarchical ids by default; the OpenTelemetry SDK switches the process to W3C. A .NET Framework host without the
  SDK sets `Activity.DefaultIdFormat = ActivityIdFormat.W3C` at startup.
- **AMQP headers.** `traceparent`, `tracestate` and `baggage` are also written to the AMQP message headers, so
  consumers that do not read the CarrotMQ body (other clients, other languages, broker tooling) can continue the
  trace. CarrotMQ consumers read the body. If you also listen to RabbitMQ.Client's own activity sources
  (`RabbitMQ.Client.*`), listen to `CarrotMQ.ActivitySource` too: RabbitMQ.Client then overwrites these AMQP headers
  with its publish span, and only the CarrotMQ producer span makes that span part of the sender's trace.
