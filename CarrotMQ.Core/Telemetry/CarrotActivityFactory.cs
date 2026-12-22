using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using CarrotMQ.Core.Configuration;
using CarrotMQ.Core.Protocol;
using Microsoft.Extensions.Options;
using OtelBaggage = OpenTelemetry.Baggage;

namespace CarrotMQ.Core.Telemetry;

/// <summary>
/// Factory for creating <see cref="Activity" /> for CarrotMQ tracing
/// </summary>
public static class CarrotActivityFactory
{
    /// <summary>
    /// Key for remote service name in the activity tags.
    /// </summary>
    public const string CarrotRemoteServiceNameKey = "carrotmq.remote_service_name";

    /// <summary>
    /// Key for service name in the activity tags.
    /// </summary>
    public const string CarrotServiceNameKey = "carrotmq.service_name";

    /// <summary>
    /// Key for the VHost in the activity tags
    /// </summary>
    public const string CarrotVHostNameKey = "carrotmq.v_host";

    private const int TraceIdLength = 32;
    private const int SpanIdLength = 16;

    /// <summary>
    /// The <see cref="System.Diagnostics.ActivitySource" /> used for CarrotMQ tracing.
    /// </summary>
    private static readonly ActivitySource ActivitySource = new(Names.CarrotActivitySourceName);

    /// <summary>
    /// Creates a new Consumer tracing activity, parented to the sender's trace context in <paramref name="header" />.
    /// When <see cref="CarrotTracingOptions.PropagateBaggage" /> is set, the header's baggage is added to the activity
    /// and replaces <c>OpenTelemetry.Baggage.Current</c> of the calling execution context; callers restore the previous
    /// value when the message is done.
    /// </summary>
    /// <param name="header">The CarrotMQ header containing tracing information.</param>
    /// <param name="serviceName">The name of the service creating the activity.</param>
    /// <param name="vhost">The rabbitMq VHost to which the service creating the activity is connected.</param>
    /// <param name="carrotTracingOptions">Options for CarrotMQ tracing.</param>
    /// <returns>The created <see cref="Activity" /> if successful; otherwise, <c>null</c>.</returns>
    public static Activity? CreateConsumerActivity(
        CarrotHeader header,
        string serviceName,
        string vhost,
        IOptions<CarrotTracingOptions> carrotTracingOptions)
    {
        var parentContext = CreateParentContext(header);
        var activity = ActivitySource.StartActivity(header.CalledMethod, ActivityKind.Consumer, parentContext);

        if (activity != null)
        {
            activity.AddTag(CarrotRemoteServiceNameKey, header.ServiceName);
            activity.AddTag(CarrotServiceNameKey, serviceName);
            activity.AddTag(CarrotVHostNameKey, vhost);
            carrotTracingOptions.Value.EnrichConsumeActivityWithHeader.Invoke(activity, header);
        }

        if (carrotTracingOptions.Value.PropagateBaggage)
        {
            RestoreBaggage(header, activity);
        }

        return activity;
    }

    /// <summary>
    /// Creates a new Producer tracing activity and stamps its trace context into <paramref name="header" />.
    /// Without an activity, the ambient <see cref="Activity.Current" /> is stamped unless the header already carries a
    /// <see cref="CarrotHeader.TraceParent" />. When <see cref="CarrotTracingOptions.PropagateBaggage" /> is set, a
    /// <c>null</c> header baggage is filled from the ambient baggage (an empty one is kept), and the header's baggage is
    /// added to the activity.
    /// </summary>
    /// <param name="header">The CarrotMQ header containing tracing information.</param>
    /// <param name="serviceName">The name of the service creating the activity.</param>
    /// <param name="vhost">The rabbitMq VHost to which the service creating the activity is connected.</param>
    /// <param name="carrotTracingOptions">Options for CarrotMQ tracing.</param>
    /// <returns>The created <see cref="Activity" /> if successful; otherwise, <c>null</c>.</returns>
    public static Activity? CreateProducerActivity(
        CarrotHeader header,
        string serviceName,
        string vhost,
        IOptions<CarrotTracingOptions> carrotTracingOptions)
    {
        var propagateBaggage = carrotTracingOptions.Value.PropagateBaggage;
        if (propagateBaggage && header.Baggage is null)
        {
            StampBaggage(header);
        }

        var parentContext = CreateParentContext(header);
        if (IsAmbientContext(parentContext))
        {
            // The header names the ambient activity: start as its local child.
            parentContext = default;
        }

        var activity = ActivitySource.StartActivity(header.CalledMethod, ActivityKind.Producer, parentContext);

        if (activity != null)
        {
            activity.AddTag(CarrotServiceNameKey, serviceName);
            activity.AddTag(CarrotVHostNameKey, vhost);
            carrotTracingOptions.Value.EnrichPublishActivityWithHeader.Invoke(activity, header);

            if (propagateBaggage)
            {
                AddBaggage(activity, W3CBaggage.Parse(header.Baggage));
            }

            StampTraceContext(header, activity);
        }
        else if (header.TraceParent is null && Activity.Current is { } current)
        {
            StampTraceContext(header, current);
        }

        return activity;
    }

    /// <summary>
    /// Writes the trace context of <paramref name="activity" /> into <paramref name="header" />: the W3C
    /// <see cref="CarrotHeader.TraceParent" /> and <see cref="CarrotHeader.TraceState" />, and the legacy ids.
    /// Writes nothing for a non-W3C activity, which has no trace or span id.
    /// </summary>
    internal static void StampTraceContext(CarrotHeader header, Activity activity)
    {
        if (activity.IdFormat != ActivityIdFormat.W3C) return;

        var traceId = activity.TraceId.ToHexString();
        var spanId = activity.SpanId.ToHexString();
        var flags = ((byte)activity.ActivityTraceFlags).ToString("x2", CultureInfo.InvariantCulture);

        header.TraceParent = $"00-{traceId}-{spanId}-{flags}";
        header.TraceState = activity.TraceStateString;
#pragma warning disable CS0618 // Still written for peers that do not know TraceParent.
        header.TraceId = traceId;
        header.SpanId = spanId;
#pragma warning restore CS0618
    }

    /// <summary>
    /// Writes the ambient baggage into <see cref="CarrotHeader.Baggage" />: the entries of
    /// <see cref="Activity.Current" />, overlaid by <c>OpenTelemetry.Baggage.Current</c>.
    /// </summary>
    internal static void StampBaggage(CarrotHeader header)
    {
        var entries = new Dictionary<string, string?>(StringComparer.Ordinal);

        if (Activity.Current is { } current)
        {
            // Activity.Baggage lists the nearest entry for a key first.
            foreach (var entry in current.Baggage)
            {
                if (!entries.ContainsKey(entry.Key)) entries[entry.Key] = entry.Value;
            }
        }

        foreach (var entry in OtelBaggage.Current)
        {
            entries[entry.Key] = entry.Value;
        }

        header.Baggage = W3CBaggage.Serialize(entries);
    }

    private static void RestoreBaggage(CarrotHeader header, Activity? activity)
    {
        var entries = W3CBaggage.Parse(header.Baggage);

        if (activity != null) AddBaggage(activity, entries);

        var baggage = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (!baggage.ContainsKey(entry.Key)) baggage[entry.Key] = entry.Value;
        }

        // Replaces the ambient baggage even when the message carries none.
        OtelBaggage.Current = baggage.Count == 0 ? default : OtelBaggage.Create(baggage);
    }

    private static void AddBaggage(Activity activity, IReadOnlyList<KeyValuePair<string, string>> entries)
    {
        // Reverse order, so the first header entry for a key ends up nearest.
        for (var i = entries.Count - 1; i >= 0; i--)
        {
            var entry = entries[i];
            if (!string.Equals(activity.GetBaggageItem(entry.Key), entry.Value, StringComparison.Ordinal))
            {
                activity.SetBaggage(entry.Key, entry.Value);
            }
        }
    }

    private static bool IsAmbientContext(ActivityContext context)
    {
        return context != default
            && Activity.Current is { } current
            && current.TraceId == context.TraceId
            && current.SpanId == context.SpanId;
    }

    private static ActivityContext CreateParentContext(CarrotHeader header)
    {
        if (header.TraceParent is not null
            && ActivityContext.TryParse(header.TraceParent, header.TraceState, isRemote: true, out var context))
        {
            return context;
        }

#pragma warning disable CS0618 // Fallback for peers that send the legacy ids only.
        return TryCreateFromIds(header.TraceId, header.SpanId, out context) ? context : default;
#pragma warning restore CS0618
    }

    private static bool TryCreateFromIds(string? traceId, string? spanId, out ActivityContext context)
    {
        context = default;
        if (!IsLowerHex(traceId, TraceIdLength)) return false;

        var hasSpanId = IsLowerHex(spanId, SpanIdLength);
        if (!hasSpanId && !string.IsNullOrEmpty(spanId)) return false;

#if NET
        var activityTraceId = ActivityTraceId.CreateFromString(traceId);
        var activitySpanId = hasSpanId ? ActivitySpanId.CreateFromString(spanId) : default;
#else
        var activityTraceId = ActivityTraceId.CreateFromString(traceId!.ToCharArray());
        var activitySpanId = hasSpanId ? ActivitySpanId.CreateFromString(spanId!.ToCharArray()) : default;
#endif

        // Legacy senders cannot say whether they sampled, so their messages stay recorded.
        context = new ActivityContext(activityTraceId, activitySpanId, ActivityTraceFlags.Recorded, isRemote: true);

        return true;
    }

    private static bool IsLowerHex(string? value, int length)
    {
        if (value is null || value.Length != length) return false;

        var allZero = true;
        foreach (var c in value)
        {
            if (c is not (>= '0' and <= '9' or >= 'a' and <= 'f')) return false;
            if (c != '0') allZero = false;
        }

        return !allZero;
    }
}
