using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace DeskDashboard.KvmAgent.Diagnostics;

public enum LogLevelShown { All, Warnings, Errors }

/// <summary>One line of the agent's log ("2026-11-26 07:19:58.445 warn KvmAgent: Hub connection lost …").</summary>
public sealed record LogEntry(DateTime At, string Level, string Category, string Message)
{
    public bool IsWarning => Level == "warn";
    public bool IsError => Level is "fail" or "crit";

    /// <summary>"WRN", "ERR", "INF" (the log viewer's level column).</summary>
    public string Short => IsError ? "ERR" : IsWarning ? "WRN" : "INF";
}

/// <summary>
/// The agent's own log for the About &amp; logs page (Phase 8.7): today's file, newest first, filtered and searched.
/// No UI here.
/// </summary>
public static partial class AgentLog
{
    public static string TodayFile(string directory, DateTime? today = null) =>
        Path.Combine(directory, $"kvmagent-{(today ?? DateTime.Now):yyyyMMdd}.log");

    public static LogEntry? Parse(string line)
    {
        var m = LineRegex().Match(line);
        if (!m.Success || !DateTime.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) return null;
        return new LogEntry(at, m.Groups[2].Value, m.Groups[3].Value, m.Groups[4].Value);
    }

    /// <summary>The newest <paramref name="max"/> entries first, of the chosen level and containing every search word.</summary>
    public static IReadOnlyList<LogEntry> Filter(IEnumerable<LogEntry> entries, LogLevelShown level, string? search, int max = 500)
    {
        var words = (search ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return entries
            .Where(e => level switch { LogLevelShown.Errors => e.IsError, LogLevelShown.Warnings => e.IsWarning || e.IsError, _ => true })
            .Where(e => words.All(w => e.Message.Contains(w, StringComparison.OrdinalIgnoreCase) || e.Category.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .Reverse()
            .Take(max)
            .ToList();
    }

    /// <summary>Today's entries (the file is shared with the logger: opened read-write-shared).</summary>
    public static IReadOnlyList<LogEntry> ReadToday(string directory)
    {
        var path = TodayFile(directory);
        if (!File.Exists(path)) return [];
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var list = new List<LogEntry>();
            while (reader.ReadLine() is { } line)
                if (Parse(line) is { } e) list.Add(e);
            return list;
        }
        catch (IOException) { return []; }
    }

    [GeneratedRegex(@"^(\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3}) (\w{4}) ([^:]+): (.*)$")]
    private static partial Regex LineRegex();
}

/// <summary>What "Copy diagnostics" puts on the clipboard for a bug report: no token, no message contents.</summary>
public static class AgentDiagnostics
{
    public static string Build(
        string version, DateTimeOffset? built, AgentOptions options, string configPath, string connection, string headline,
        string hotkey, string update, IEnumerable<LogEntry> log, DateTimeOffset now)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"DeskDashboard Agent {version}{(built is { } b ? $" (built {b:yyyy-MM-dd HH:mm} UTC)" : "")}");
        sb.AppendLine($"Copied {now:yyyy-MM-dd HH:mm:ss zzz} · {RuntimeInformation.OSDescription} · .NET {Environment.Version}");
        sb.AppendLine($"Running from {Environment.ProcessPath} (installed copy: {(Installer.IsInstalledCopy ? "yes" : "no")})");
        sb.AppendLine($"Settings: {configPath}");
        sb.AppendLine();
        sb.AppendLine($"This PC: {options.MachineId} (\"{options.DisplayName}\")");
        sb.AppendLine($"Panel: {options.DashboardUrl} · {connection}");
        sb.AppendLine($"Token: {Settings.AgentSettingsFile.Mask(options.Token)}");
        sb.AppendLine($"KVM: {headline}");
        sb.AppendLine($"Hotkey: {options.ToggleHotkey} ({hotkey})");
        sb.AppendLine($"Devices: {string.Join(", ", options.Devices.Select(d => $"{d.Role} {d.Vid}:{d.Pid}"))}");
        sb.AppendLine($"Timing: heartbeat {options.HeartbeatSeconds} s, poll {options.PollSeconds} s, debounce {options.DebounceMilliseconds} ms");
        sb.AppendLine($"Update: {update}");
        sb.AppendLine();
        var lines = log.TakeLast(200).ToList();
        sb.AppendLine($"Log (last {lines.Count} lines):");
        foreach (var e in lines)
            sb.AppendLine($"{e.At:HH:mm:ss.fff} {e.Short} {e.Category}: {Scrub(e.Message, options.Token)}");
        return sb.ToString();
    }

    /// <summary>The token never leaves in a report, even if something logged it.</summary>
    private static string Scrub(string message, string token) =>
        token.Length >= 8 ? message.Replace(token, Settings.AgentSettingsFile.Mask(token), StringComparison.Ordinal) : message;
}
