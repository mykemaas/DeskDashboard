using System.Text.Json;
using DeskDashboard.KvmAgent.Launchers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DeskDashboard.KvmAgent.Panels;

/// <summary>
/// The PC's context-panel profiles in <c>panels.json</c> next to the agent's config (beside launchers.json), watched
/// and reloaded. An unreadable or invalid file keeps the last good profiles and logs why.
/// </summary>
public sealed class PanelStore : IDisposable
{
    public const string FileName = "panels.json";

    private readonly ILogger _logger;
    private readonly FileSystemWatcher? _watcher;
    private readonly System.Threading.Timer _reloadDebounce;
    private string? _lastText;

    public PanelStore(string directory, ILogger? logger = null, bool watch = true)
    {
        _logger = logger ?? NullLogger.Instance;
        Directory_ = directory;
        Path = System.IO.Path.Combine(directory, FileName);
        _reloadDebounce = new System.Threading.Timer(_ => Reload());
        Reload();
        if (!watch || !Directory.Exists(directory)) return;
        _watcher = new FileSystemWatcher(directory, FileName) { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size };
        FileSystemEventHandler changed = (_, _) => _reloadDebounce.Change(300, Timeout.Infinite);
        _watcher.Changed += changed;
        _watcher.Created += changed;
        _watcher.Deleted += changed;
        _watcher.Renamed += (_, _) => _reloadDebounce.Change(300, Timeout.Infinite);
        _watcher.EnableRaisingEvents = true;
    }

    public string Path { get; }

    /// <summary>The folder holding panels.json (custom PNG icons are relative to it).</summary>
    public string Directory_ { get; }

    /// <summary>The profiles as written, in file order.</summary>
    public IReadOnlyList<PanelProfile> Profiles { get; private set; } = [];

    /// <summary>The same profiles, compiled for matching.</summary>
    public IReadOnlyList<CompiledProfile> Compiled { get; private set; } = [];

    /// <summary>Why the file was last rejected, or null when the loaded profiles are the file's.</summary>
    public string? LastError { get; private set; }

    public event EventHandler? Changed;

    public void Reload()
    {
        string text;
        try { text = File.Exists(Path) ? File.ReadAllText(Path) : ""; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("{Path}: {Error}; keeping the previous profiles", Path, ex.Message);
            return;
        }
        if (text == _lastText) return;
        var (profiles, compiled, error) = Parse(text);
        if (profiles is null)
        {
            LastError = error;
            _logger.LogWarning("{Path}: {Error}; keeping the previous {Count} profile(s)", Path, error, Profiles.Count);
            return;
        }
        _lastText = text;
        LastError = null;
        Profiles = profiles;
        Compiled = compiled!;
        _logger.LogInformation("Loaded {Count} panel profile(s) from {Path}", profiles.Count, Path);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Writes the profiles atomically (the editor). Throws with the reason if they aren't valid.</summary>
    public void Save(IReadOnlyList<PanelProfile> profiles)
    {
        if (Validate(profiles) is { } problem) throw new InvalidOperationException(problem);
        Directory.CreateDirectory(Directory_);
        var tmp = Path + ".tmp";
        File.WriteAllText(tmp, Serialize(profiles));
        File.Move(tmp, Path, overwrite: true);
        Reload();
    }

    public static string Serialize(IReadOnlyList<PanelProfile> profiles) =>
        JsonSerializer.Serialize(new PanelFile { Profiles = [.. profiles] }, LauncherStore.Json);

    public static (IReadOnlyList<PanelProfile>? Profiles, IReadOnlyList<CompiledProfile>? Compiled, string? Error) Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return ([], [], null);
        try
        {
            var file = JsonSerializer.Deserialize<PanelFile>(text, LauncherStore.Json);
            var profiles = file?.Profiles ?? [];
            var (compiled, error) = CompileAll(profiles);
            return compiled is null ? (null, null, error) : (profiles, compiled, null);
        }
        catch (JsonException ex)
        {
            return (null, null, ex.Message);
        }
    }

    public static string? Validate(IReadOnlyList<PanelProfile> profiles) => CompileAll(profiles).Error;

    private static (IReadOnlyList<CompiledProfile>? Compiled, string? Error) CompileAll(IReadOnlyList<PanelProfile> profiles)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<CompiledProfile>();
        foreach (var p in profiles)
        {
            var (c, error) = CompiledProfile.Compile(p);
            if (c is null) return (null, error);
            if (!ids.Add(p.Id)) return (null, $"Duplicate profile id '{p.Id}'.");
            list.Add(c);
        }
        return (list, null);
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _reloadDebounce.Dispose();
    }
}
