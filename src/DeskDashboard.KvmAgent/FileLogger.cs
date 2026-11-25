using Microsoft.Extensions.Logging;

namespace DeskDashboard.KvmAgent;

/// <summary>
/// Rolling log files in %LOCALAPPDATA%\DeskDashboard\KvmAgent\logs (plan/05-kvm-agent.md § Tray icon): one file per
/// day, at most 2 MB each, 7 kept. Also writes to the console when there is one (the CLI commands).
/// </summary>
public sealed class FileLoggerProvider(string directory, bool console) : ILoggerProvider
{
    private const long MaxBytes = 2 * 1024 * 1024;
    private const int KeepFiles = 7;
    private readonly Lock _gate = new();

    public static string DefaultDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskDashboard", "KvmAgent", "logs");

    public string Directory => directory;

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName.Split('.')[^1]);

    public void Dispose() { }

    internal void Write(LogLevel level, string category, string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {Short(level)} {category}: {message}";
        if (console) Console.WriteLine(line);
        lock (_gate)
        {
            try
            {
                System.IO.Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, $"kvmagent-{DateTime.Now:yyyyMMdd}.log");
                if (File.Exists(path) && new FileInfo(path).Length > MaxBytes) return; // a runaway day stops at the cap
                File.AppendAllText(path, line + Environment.NewLine);
                Prune();
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private void Prune()
    {
        var files = new DirectoryInfo(directory).GetFiles("kvmagent-*.log").OrderByDescending(f => f.Name).Skip(KeepFiles);
        foreach (var f in files) f.Delete();
    }

    private static string Short(LogLevel level) => level switch
    {
        LogLevel.Trace => "trce", LogLevel.Debug => "dbug", LogLevel.Information => "info",
        LogLevel.Warning => "warn", LogLevel.Error => "fail", _ => "crit",
    };

    private sealed class FileLogger(FileLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var message = formatter(state, exception);
            if (exception is not null) message += $" ({exception.GetType().Name}: {exception.Message})";
            provider.Write(logLevel, category, message);
        }
    }
}
