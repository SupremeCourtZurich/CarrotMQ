using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace CarrotMQ.RabbitMQ.Test.Helper;

/// <summary>
/// Logger that records each entry with the activity and scope that were current when it was logged.
/// </summary>
public sealed class CapturingLogger<T> : ILogger<T>
{
    private readonly AsyncLocal<int> _scopeDepth = new();

    public IList<LogRecord> Records { get; } = [];

    public IDisposable BeginScope<TState>(TState state) where TState : notnull
    {
        _scopeDepth.Value++;

        return new Scope(_scopeDepth);
    }

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        var activity = Activity.Current;
        Records.Add(new LogRecord(logLevel, formatter(state, exception), activity?.TraceId, activity?.SpanId, _scopeDepth.Value > 0));
    }

    public sealed class LogRecord(LogLevel level, string message, ActivityTraceId? traceId, ActivitySpanId? spanId, bool inScope)
    {
        public LogLevel Level { get; } = level;

        public string Message { get; } = message;

        public ActivityTraceId? TraceId { get; } = traceId;

        public ActivitySpanId? SpanId { get; } = spanId;

        public bool InScope { get; } = inScope;
    }

    private sealed class Scope(AsyncLocal<int> depth) : IDisposable
    {
        public void Dispose() => depth.Value--;
    }
}
