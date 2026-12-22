using CarrotMQ.Core.Protocol;
using CarrotMQ.RabbitMQ.Serialization;
using RabbitMQ.Client;

namespace CarrotMQ.RabbitMQ.Test;

#pragma warning disable CS0618 // TraceId/SpanId are deprecated but still on the wire.

[TestClass]
public sealed class ProtocolSerializerTraceTest
{
    private const string TraceParent = "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01";

    private readonly ProtocolSerializer _serializer = new();

    [TestMethod]
    public void Trace_context_and_baggage_round_trip_next_to_the_legacy_ids()
    {
        // Arrange
        var header = new CarrotHeader
        {
            TraceParent = TraceParent,
            TraceState = "congo=t61rcWkgMzE",
            Baggage = "tenant=zh",
            TraceId = "4bf92f3577b34da6a3ce929d0e0e4736",
            SpanId = "00f067aa0ba902b7"
        };

        // Act
        var json = _serializer.Serialize(new CarrotMessage(header, "{}"), new BasicProperties());
        var result = _serializer.Deserialize(json, new BasicProperties()).Header;

        // Assert
        Assert.AreEqual(header.TraceParent, result.TraceParent);
        Assert.AreEqual(header.TraceState, result.TraceState);
        Assert.AreEqual(header.Baggage, result.Baggage);
        Assert.AreEqual(header.TraceId, result.TraceId);
        Assert.AreEqual(header.SpanId, result.SpanId);
    }

    [TestMethod]
    public void Message_from_a_legacy_producer_deserializes_without_the_new_properties()
    {
        // Arrange
        const string json = """
            { "Header": { "TraceId": "4bf92f3577b34da6a3ce929d0e0e4736", "SpanId": "00f067aa0ba902b7" }, "Payload": "{}" }
            """;

        // Act
        var header = _serializer.Deserialize(json, new BasicProperties()).Header;

        // Assert
        Assert.AreEqual("4bf92f3577b34da6a3ce929d0e0e4736", header.TraceId);
        Assert.IsNull(header.TraceParent);
        Assert.IsNull(header.Baggage);
    }

    [TestMethod]
    public void Unknown_header_properties_are_ignored_as_by_a_consumer_that_predates_them()
    {
        // Arrange
        const string json = """
            { "Header": { "TraceParent": "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01", "FutureContext": "x" }, "Payload": "{}" }
            """;

        // Act
        var header = _serializer.Deserialize(json, new BasicProperties()).Header;

        // Assert
        Assert.AreEqual(TraceParent, header.TraceParent);
    }

    [TestMethod]
    public void Empty_trace_properties_are_not_written()
    {
        // Act
        var json = _serializer.Serialize(new CarrotMessage(new CarrotHeader(), "{}"), new BasicProperties());

        // Assert
        Assert.DoesNotContain("TraceParent", json, StringComparison.Ordinal);
        Assert.DoesNotContain("Baggage", json, StringComparison.Ordinal);
    }
}
