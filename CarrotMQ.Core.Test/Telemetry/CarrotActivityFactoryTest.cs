using System.Diagnostics;
using CarrotMQ.Core.Configuration;
using CarrotMQ.Core.Protocol;
using CarrotMQ.Core.Telemetry;
using Microsoft.Extensions.Options;
using OtelBaggage = OpenTelemetry.Baggage;

namespace CarrotMQ.Core.Test.Telemetry;

#pragma warning disable CS0618 // TraceId/SpanId are deprecated but still on the wire.

[TestClass]
public sealed class CarrotActivityFactoryTest
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";
    private const string SpanId = "00f067aa0ba902b7";

    private ActivityListener _listener = null!;
    private bool _sampleNothing;

    [ClassInitialize]
    public static void ClassInitialize(TestContext _)
    {
        // .NET Framework defaults to hierarchical ids; OpenTelemetry SDK hosts run with W3C.
        Activity.DefaultIdFormat = ActivityIdFormat.W3C;
    }

    [TestInitialize]
    public void Initialize()
    {
        _sampleNothing = false;
        _listener = new ActivityListener
        {
            ShouldListenTo = source => string.Equals(source.Name, Names.CarrotActivitySourceName, StringComparison.Ordinal),
            Sample = (ref options) => SampleParentBased(options)
        };
        ActivitySource.AddActivityListener(_listener);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _listener.Dispose();
        OtelBaggage.Current = default;
    }

    [TestMethod]
    public void Consumer_activity_of_an_unsampled_sender_is_not_recorded()
    {
        // Arrange
        var header = new CarrotHeader { TraceParent = $"00-{TraceId}-{SpanId}-00" };

        // Act
        using var activity = CreateConsumerActivity(header);

        // Assert
        Assert.IsNotNull(activity);
        Assert.IsFalse(activity.Recorded);
        Assert.AreEqual(TraceId, activity.TraceId.ToHexString());
        Assert.AreEqual(SpanId, activity.ParentSpanId.ToHexString());
        Assert.IsTrue(activity.HasRemoteParent);
    }

    [TestMethod]
    public void Consumer_activity_of_a_sampled_sender_is_recorded_and_keeps_the_trace_state()
    {
        // Arrange
        var header = new CarrotHeader { TraceParent = $"00-{TraceId}-{SpanId}-01", TraceState = "congo=t61rcWkgMzE" };

        // Act
        using var activity = CreateConsumerActivity(header);

        // Assert
        Assert.IsNotNull(activity);
        Assert.IsTrue(activity.Recorded);
        Assert.AreEqual(TraceId, activity.TraceId.ToHexString());
        Assert.AreEqual("congo=t61rcWkgMzE", activity.TraceStateString);
    }

    [TestMethod]
    public void Producer_activity_of_an_unsampled_parent_is_not_recorded_and_stamps_flags_00()
    {
        // Arrange
        var header = new CarrotHeader { TraceParent = $"00-{TraceId}-{SpanId}-00" };

        // Act
        using var activity = CreateProducerActivity(header);

        // Assert
        Assert.IsNotNull(activity);
        Assert.IsFalse(activity.Recorded);
        Assert.AreEqual($"00-{TraceId}-{activity.SpanId.ToHexString()}-00", header.TraceParent);
        Assert.AreEqual(TraceId, header.TraceId);
        Assert.AreEqual(activity.SpanId.ToHexString(), header.SpanId);
    }

    [TestMethod]
    public void Producer_activity_stamps_its_own_context_with_flags_01_when_recorded()
    {
        // Arrange
        var header = new CarrotHeader();

        // Act
        using var activity = CreateProducerActivity(header);

        // Assert
        Assert.IsNotNull(activity);
        AssertTraceParent(header.TraceParent, activity.TraceId, activity.SpanId, sampled: true);
    }

    [TestMethod]
    public void Producer_without_activity_stamps_the_ambient_context()
    {
        // Arrange
        _sampleNothing = true;
        using var ambient = new Activity("ambient");
        StartAmbient(ambient, ActivityTraceFlags.Recorded);
        var header = new CarrotHeader();

        // Act
        using var activity = CreateProducerActivity(header);

        // Assert
        Assert.IsNull(activity);
        AssertTraceParent(header.TraceParent, ambient.TraceId, ambient.SpanId, sampled: true);
        Assert.AreEqual(ambient.TraceId.ToHexString(), header.TraceId);
    }

    [TestMethod]
    public void Producer_without_activity_keeps_an_existing_trace_parent()
    {
        // Arrange
        _sampleNothing = true;
        using var ambient = new Activity("ambient");
        StartAmbient(ambient, ActivityTraceFlags.Recorded);
        var header = new CarrotHeader { TraceParent = $"00-{TraceId}-{SpanId}-01" };

        // Act
        using var activity = CreateProducerActivity(header);

        // Assert
        Assert.AreEqual($"00-{TraceId}-{SpanId}-01", header.TraceParent);
    }

    [TestMethod]
    public void Producer_activity_under_a_hierarchical_ambient_activity_stamps_its_own_w3c_context()
    {
        // Arrange
        using var ambient = new Activity("legacy");
        ambient.SetIdFormat(ActivityIdFormat.Hierarchical);
        ambient.ActivityTraceFlags = ActivityTraceFlags.Recorded;
        ambient.Start();
        var header = new CarrotHeader();

        // Act
        using var activity = CreateProducerActivity(header);

        // Assert
        Assert.IsNotNull(activity);
        Assert.AreEqual(ActivityIdFormat.W3C, activity.IdFormat);
        AssertTraceParent(header.TraceParent, activity.TraceId, activity.SpanId, sampled: true);
    }

    [TestMethod]
    public void Producer_without_activity_under_a_hierarchical_ambient_activity_stamps_no_trace_context()
    {
        // Arrange
        _sampleNothing = true;
        using var ambient = new Activity("legacy");
        ambient.SetIdFormat(ActivityIdFormat.Hierarchical);
        ambient.ActivityTraceFlags = ActivityTraceFlags.Recorded;
        ambient.Start();
        var header = new CarrotHeader();

        // Act
        using var activity = CreateProducerActivity(header);

        // Assert
        Assert.IsNull(header.TraceParent);
        Assert.IsNull(header.TraceState);
        Assert.IsNull(header.TraceId);
        Assert.IsNull(header.SpanId);
    }

    [TestMethod]
    public void Consumer_activity_of_a_legacy_sender_with_ids_only_is_parented_and_recorded()
    {
        // Arrange
        var header = new CarrotHeader { TraceId = TraceId, SpanId = SpanId };

        // Act
        using var activity = CreateConsumerActivity(header);

        // Assert
        Assert.IsNotNull(activity);
        Assert.IsTrue(activity.Recorded);
        Assert.AreEqual(TraceId, activity.TraceId.ToHexString());
        Assert.AreEqual(SpanId, activity.ParentSpanId.ToHexString());
    }

    [TestMethod]
    public void Consumer_activity_falls_back_to_the_ids_when_the_trace_parent_is_invalid()
    {
        // Arrange
        var header = new CarrotHeader { TraceParent = "not-a-traceparent", TraceId = TraceId, SpanId = SpanId };

        // Act
        using var activity = CreateConsumerActivity(header);

        // Assert
        Assert.IsNotNull(activity);
        Assert.AreEqual(TraceId, activity.TraceId.ToHexString());
    }

    [TestMethod]
    [DataRow("xyz", SpanId)]
    [DataRow("4BF92F3577B34DA6A3CE929D0E0E4736", SpanId)]
    [DataRow(TraceId, "not-a-span")]
    public void Consumer_activity_with_malformed_ids_starts_a_new_trace(string traceId, string spanId)
    {
        // Arrange
        var header = new CarrotHeader { TraceId = traceId, SpanId = spanId };

        // Act
        using var activity = CreateConsumerActivity(header);

        // Assert
        Assert.IsNotNull(activity);
        Assert.AreNotEqual(TraceId, activity.TraceId.ToHexString());
        Assert.AreEqual(default, activity.ParentSpanId);
    }

    [TestMethod]
    public void Consumer_restores_the_header_baggage_into_both_stores()
    {
        // Arrange
        var header = new CarrotHeader { Baggage = "tenant=zh%20court,user=jdoe" };

        // Act
        using var activity = CreateConsumerActivity(header);

        // Assert
        Assert.IsNotNull(activity);
        Assert.AreEqual("zh court", activity.GetBaggageItem("tenant"));
        Assert.AreEqual("jdoe", activity.GetBaggageItem("user"));
        Assert.AreEqual("zh court", OtelBaggage.GetBaggage("tenant"));
        Assert.AreEqual("jdoe", OtelBaggage.GetBaggage("user"));
    }

    [TestMethod]
    public void Consumer_ignores_the_header_baggage_when_propagation_is_disabled()
    {
        // Arrange
        var header = new CarrotHeader { Baggage = "tenant=zh" };

        // Act
        using var activity = CreateConsumerActivity(header, new CarrotTracingOptions { PropagateBaggage = false });

        // Assert
        Assert.IsNotNull(activity);
        Assert.IsNull(activity.GetBaggageItem("tenant"));
        Assert.IsNull(OtelBaggage.GetBaggage("tenant"));
    }

    [TestMethod]
    public void Producer_stamps_the_union_of_both_baggage_stores_with_OpenTelemetry_winning()
    {
        // Arrange
        using var ambient = new Activity("ambient");
        StartAmbient(ambient, ActivityTraceFlags.Recorded);
        ambient.AddBaggage("a", "1");
        ambient.AddBaggage("b", "2");
        OtelBaggage.Current = OtelBaggage.Create(new Dictionary<string, string> { ["b"] = "3", ["c"] = "4" });
        var header = new CarrotHeader();

        // Act
        using var activity = CreateProducerActivity(header);

        // Assert
        var entries = W3CBaggage.Parse(header.Baggage).ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
        CollectionAssert.AreEquivalent(
            new Dictionary<string, string> { ["a"] = "1", ["b"] = "3", ["c"] = "4" },
            entries);
    }

    [TestMethod]
    public void Producer_keeps_existing_header_baggage_and_applies_it_to_its_activity()
    {
        // Arrange
        OtelBaggage.Current = OtelBaggage.Create(new Dictionary<string, string> { ["tenant"] = "ambient" });
        var header = new CarrotHeader { Baggage = "tenant=request" };

        // Act
        using var activity = CreateProducerActivity(header);

        // Assert
        Assert.AreEqual("tenant=request", header.Baggage);
        Assert.IsNotNull(activity);
        Assert.AreEqual("request", activity.GetBaggageItem("tenant"));
    }

    [TestMethod]
    public void Producer_keeps_empty_header_baggage_instead_of_the_ambient_baggage()
    {
        // Arrange
        OtelBaggage.Current = OtelBaggage.Create(new Dictionary<string, string> { ["tenant"] = "publisher" });
        var header = new CarrotHeader { Baggage = string.Empty };

        // Act
        using var activity = CreateProducerActivity(header);

        // Assert
        Assert.AreEqual(string.Empty, header.Baggage);
        Assert.IsNotNull(activity);
        Assert.IsNull(activity.GetBaggageItem("tenant"));
    }

    [TestMethod]
    public void Producer_stamps_no_baggage_when_propagation_is_disabled()
    {
        // Arrange
        OtelBaggage.Current = OtelBaggage.Create(new Dictionary<string, string> { ["tenant"] = "zh" });
        var header = new CarrotHeader();

        // Act
        using var activity = CreateProducerActivity(header, new CarrotTracingOptions { PropagateBaggage = false });

        // Assert
        Assert.IsNull(header.Baggage);
    }

    private static Activity? CreateConsumerActivity(CarrotHeader header, CarrotTracingOptions? options = null)
    {
        return CarrotActivityFactory.CreateConsumerActivity(header, "service", "/", Options.Create(options ?? new CarrotTracingOptions()));
    }

    private static Activity? CreateProducerActivity(CarrotHeader header, CarrotTracingOptions? options = null)
    {
        return CarrotActivityFactory.CreateProducerActivity(header, "service", "/", Options.Create(options ?? new CarrotTracingOptions()));
    }

    internal static void AssertTraceParent(string? traceParent, ActivityTraceId traceId, ActivitySpanId spanId, bool sampled)
    {
        Assert.IsNotNull(traceParent);
        var parts = traceParent.Split('-');
        Assert.HasCount(4, parts);
        Assert.AreEqual("00", parts[0]);
        Assert.AreEqual(traceId.ToHexString(), parts[1]);
        Assert.AreEqual(spanId.ToHexString(), parts[2]);
        var flags = Convert.ToByte(parts[3], 16);
        Assert.AreEqual(sampled, (flags & (byte)ActivityTraceFlags.Recorded) != 0, $"Sampled flag in '{traceParent}'.");
    }

    private static void StartAmbient(Activity activity, ActivityTraceFlags flags)
    {
        activity.SetIdFormat(ActivityIdFormat.W3C);
        activity.ActivityTraceFlags = flags;
        activity.Start();
    }

    private ActivitySamplingResult SampleParentBased(ActivityCreationOptions<ActivityContext> options)
    {
        if (_sampleNothing) return ActivitySamplingResult.None;
        if (options.Parent == default) return ActivitySamplingResult.AllDataAndRecorded;

        return (options.Parent.TraceFlags & ActivityTraceFlags.Recorded) != ActivityTraceFlags.None
            ? ActivitySamplingResult.AllDataAndRecorded
            : ActivitySamplingResult.PropagationData;
    }
}
