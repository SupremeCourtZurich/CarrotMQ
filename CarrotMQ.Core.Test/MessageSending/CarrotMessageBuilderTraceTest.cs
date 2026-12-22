using System.Diagnostics;
using CarrotMQ.Core.Configuration;
using CarrotMQ.Core.Dto;
using CarrotMQ.Core.MessageProcessing;
using CarrotMQ.Core.MessageSending;
using CarrotMQ.Core.Protocol;
using CarrotMQ.Core.Serialization;
using CarrotMQ.Core.Test.Helper;
using CarrotMQ.Core.Test.Telemetry;
using Microsoft.Extensions.Options;
using OtelBaggage = OpenTelemetry.Baggage;

namespace CarrotMQ.Core.Test.MessageSending;

#pragma warning disable CS0618 // TraceId/SpanId are deprecated but still on the wire.

[TestClass]
public sealed class CarrotMessageBuilderTraceTest
{
    private readonly IEvent<TestDto, TestExchangeEndPoint> _event = new TestDto(1);

    [TestCleanup]
    public void Cleanup()
    {
        OtelBaggage.Current = default;
    }

    [TestMethod]
    public async Task Build_stamps_the_ambient_trace_context()
    {
        // Arrange
        using var ambient = new Activity("ambient");
        ambient.SetIdFormat(ActivityIdFormat.W3C);
        ambient.Start();
        ambient.TraceStateString = "congo=t61rcWkgMzE";
        var builder = CreateBuilder();

        // Act
        var message = await builder.BuildCarrotMessageAsync(_event, null, null, CancellationToken.None);

        // Assert
        var header = message.Header;
        CarrotActivityFactoryTest.AssertTraceParent(header.TraceParent, ambient.TraceId, ambient.SpanId, sampled: false);
        Assert.AreEqual("congo=t61rcWkgMzE", header.TraceState);
        Assert.AreEqual(ambient.TraceId.ToHexString(), header.TraceId);
        Assert.AreEqual(ambient.SpanId.ToHexString(), header.SpanId);
    }

    [TestMethod]
    public async Task Build_without_ambient_activity_stamps_no_trace_context()
    {
        // Arrange
        Assert.IsNull(Activity.Current);
        var builder = CreateBuilder();

        // Act
        var message = await builder.BuildCarrotMessageAsync(_event, null, null, CancellationToken.None);

        // Assert
        Assert.IsNull(message.Header.TraceParent);
        Assert.IsNull(message.Header.TraceId);
    }

    [TestMethod]
    public async Task Build_under_a_hierarchical_ambient_activity_stamps_no_trace_context()
    {
        // Arrange
        using var ambient = new Activity("legacy");
        ambient.SetIdFormat(ActivityIdFormat.Hierarchical);
        ambient.Start();
        var builder = CreateBuilder();

        // Act
        var message = await builder.BuildCarrotMessageAsync(_event, null, null, CancellationToken.None);

        // Assert
        Assert.IsNull(message.Header.TraceParent);
        Assert.IsNull(message.Header.TraceId);
        Assert.IsNull(message.Header.SpanId);
    }

    [TestMethod]
    public async Task Build_stamps_the_ambient_baggage()
    {
        // Arrange
        OtelBaggage.Current = OtelBaggage.Create(new Dictionary<string, string> { ["tenant"] = "zh" });
        var builder = CreateBuilder();

        // Act
        var message = await builder.BuildCarrotMessageAsync(_event, null, null, CancellationToken.None);

        // Assert
        Assert.AreEqual("tenant=zh", message.Header.Baggage);
    }

    [TestMethod]
    public async Task Build_stamps_empty_baggage_without_ambient_baggage()
    {
        // Arrange
        var builder = CreateBuilder();

        // Act
        var message = await builder.BuildCarrotMessageAsync(_event, null, null, CancellationToken.None);

        // Assert
        Assert.AreEqual(string.Empty, message.Header.Baggage);
    }

    [TestMethod]
    public async Task Build_keeps_empty_baggage_through_a_serializer_round_trip()
    {
        // Arrange
        var serializer = new DefaultCarrotSerializer();
        var message = await CreateBuilder().BuildCarrotMessageAsync(_event, null, null, CancellationToken.None);

        // Act
        var stored = serializer.Deserialize<CarrotMessage>(serializer.Serialize(message));

        // Assert
        Assert.IsNotNull(stored);
        Assert.AreEqual(string.Empty, stored.Header.Baggage);
    }

    [TestMethod]
    public async Task Build_stamps_no_baggage_when_propagation_is_disabled()
    {
        // Arrange
        OtelBaggage.Current = OtelBaggage.Create(new Dictionary<string, string> { ["tenant"] = "zh" });
        var builder = CreateBuilder(new CarrotTracingOptions { PropagateBaggage = false });

        // Act
        var message = await builder.BuildCarrotMessageAsync(_event, null, null, CancellationToken.None);

        // Assert
        Assert.IsNull(message.Header.Baggage);
    }

    private static CarrotMessageBuilder CreateBuilder(CarrotTracingOptions? options = null)
    {
        return new CarrotMessageBuilder(
            [],
            new DefaultCarrotSerializer(),
            new DefaultRoutingKeyResolver(),
            Options.Create(options ?? new CarrotTracingOptions()));
    }
}
