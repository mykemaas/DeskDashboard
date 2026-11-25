using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DeskDashboard.KvmAgent.Launchers;

public enum IfRunning { Launch, Activate, Ignore }

/// <summary>One entry of launchers.json (plan/05-kvm-agent.md § Program launchers). Only Id, Name and the icon reach the Pi.</summary>
public sealed record Launcher
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";

    /// <summary>An exe, .lnk, URL or URI scheme, <c>shell:AppsFolder\&lt;AUMID&gt;</c>, or a folder. %VARIABLES% are expanded.</summary>
    public string Target { get; init; } = "";

    public string? Arguments { get; init; }
    public string? WorkingDirectory { get; init; }
    public IfRunning IfRunning { get; init; } = IfRunning.Launch;

    /// <summary>A PNG to use instead of the target's own icon.</summary>
    public string? Icon { get; init; }

    /// <summary>False: only in the panel's "More" overlay.</summary>
    public bool OnPanel { get; init; } = true;
}

public sealed record LauncherFile(List<Launcher> Launchers);

/// <summary>
/// The PC's own launcher list in <c>launchers.json</c> next to the agent's config, watched and reloaded (the editor or a
/// hand edit). An unreadable file keeps the last good list and logs why.
/// </summary>
public sealed partial class LauncherStore : IDisposable
{
    public const string FileName = "launchers.json";

    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly ILogger _logger;
    private readonly FileSystemWatcher? _watcher;
    private readonly System.Threading.Timer _reloadDebounce;
    private IReadOnlyList<Launcher> _launchers = [];

    public LauncherStore(string directory, ILogger? logger = null, bool watch = true)
    {
        _logger = logger ?? NullLogger.Instance;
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

    public IReadOnlyList<Launcher> Launchers => _launchers;

    /// <summary>The list changed (after a reload that produced a different list).</summary>
    public event EventHandler? Changed;

    public Launcher? Find(string id) => _launchers.FirstOrDefault(l => string.Equals(l.Id, id, StringComparison.OrdinalIgnoreCase));

    public void Reload()
    {
        var (list, error) = Read(Path);
        if (list is null)
        {
            _logger.LogWarning("{Path}: {Error}; keeping the previous {Count} launcher(s)", Path, error, _launchers.Count);
            return;
        }
        if (list.SequenceEqual(_launchers)) return;
        _launchers = list;
        _logger.LogInformation("Loaded {Count} launcher(s) from {Path}", list.Count, Path);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Writes the list atomically (the editor). The watcher reloads it.</summary>
    public void Save(IReadOnlyList<Launcher> launchers)
    {
        if (Validate(launchers) is { } problem) throw new InvalidOperationException(problem);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        var tmp = Path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(new LauncherFile([.. launchers]), Json));
        File.Move(tmp, Path, overwrite: true);
        Reload();
    }

    /// <summary>The file's launchers, or why they can't be used. A missing file is an empty list.</summary>
    public static (IReadOnlyList<Launcher>? List, string? Error) Read(string path)
    {
        if (!File.Exists(path)) return ([], null);
        try
        {
            var file = JsonSerializer.Deserialize<LauncherFile>(File.ReadAllText(path), Json);
            var list = file?.Launchers ?? [];
            return Validate(list) is { } problem ? (null, problem) : (list, null);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return (null, ex.Message);
        }
    }

    public static string? Validate(IReadOnlyList<Launcher> launchers)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in launchers)
        {
            if (!IdRegex().IsMatch(l.Id)) return $"Launcher id '{l.Id}' must be 1–64 letters, digits, - or _.";
            if (!ids.Add(l.Id)) return $"Duplicate launcher id '{l.Id}'.";
            if (string.IsNullOrWhiteSpace(l.Name)) return $"Launcher '{l.Id}' needs a name.";
            if (string.IsNullOrWhiteSpace(l.Target)) return $"Launcher '{l.Id}' needs a target.";
        }
        return launchers.Count > DeskDashboard.Contracts.LauncherListDto.MaxLaunchers ? "Too many launchers." : null;
    }

    /// <summary>A free id made from a name: "VS Code" → "vs-code", "vs-code-2", ….</summary>
    public static string NewId(string name, IEnumerable<string> taken)
    {
        var slug = SlugRegex().Replace(name.ToLowerInvariant(), "-").Trim('-');
        if (slug.Length == 0) slug = "launcher";
        if (slug.Length > 56) slug = slug[..56];
        var used = taken.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var id = slug;
        for (var n = 2; used.Contains(id); n++) id = $"{slug}-{n}";
        return id;
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _reloadDebounce.Dispose();
    }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_-]{0,63}$")]
    private static partial Regex IdRegex();

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex SlugRegex();
}
