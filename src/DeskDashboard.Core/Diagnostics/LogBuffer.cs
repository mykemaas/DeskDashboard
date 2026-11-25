using Microsoft.Extensions.Logging;

namespace DeskDashboard.Core.Diagnostics;

public sealed record LogLine(DateTimeOffset Time, LogLevel Level, string Category, string Message)
{
    public string LevelText => Level switch
    {
        LogLevel.Trace => "trce",
        LogLevel.Debug => "dbug",
        LogLevel.Information => "info",
        LogLevel.Warning => "warn",
        LogLevel.Error => "fail",
        LogLevel.Critical => "crit",
        _ => "    ",
    };
}

/// <summary>
/// The last <see cref="Capacity"/> log lines in memory, for the admin System page's live tail. Kept in-process because
/// the service user can't read the system journal for its own unit (and it works on the dev PC too).
/// </summary>
public sealed class LogBuffer
{
    public const int Capacity = 500;
    private readonly LinkedList<LogLine> _lines = new();
    private readonly Lock _gate = new();

    /// <summary>Raised (on the logging thread) after a line is added.</summary>
    public event EventHandler<LogLine>? Added;

    public IReadOnlyList<LogLine> Snapshot()
    {
        lock (_gate) return _lines.ToList();
    }

    public void Add(LogLine line)
    {
        lock (_gate)
        {
            _lines.AddLast(line);
            while (_lines.Count > Capacity) _lines.RemoveFirst();
        }
        Added?.Invoke(this, line);
    }
}

/// <summary>Feeds <see cref="LogBuffer"/>. The usual Logging:LogLevel filters apply.</summary>
public sealed class LogBufferProvider(LogBuffer buffer, TimeProvider? time = null) : ILoggerProvider
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public ILogger CreateLogger(string categoryName) => new BufferLogger(buffer, ShortCategory(categoryName), _time);

    public void Dispose() { }

    /// <summary>"DeskDashboard.Core.Weather.WeatherService" → "WeatherService".</summary>
    internal static string ShortCategory(string category) =>
        category.LastIndexOf('.') is var i and >= 0 ? category[(i + 1)..] : category;

    private sealed class BufferLogger(LogBuffer buffer, string category, TimeProvider time) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var message = formatter(state, exception);
            if (exception is not null) message += $" ({exception.GetType().Name}: {exception.Message})";
            buffer.Add(new LogLine(time.GetLocalNow(), logLevel, category, message));
        }
    }
}
