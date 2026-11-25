using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DeskDashboard.Core.Settings;

public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    /// <summary>App state directory: <c>/var/lib/deskdashboard</c> on the Pi.</summary>
    public string DataDir { get; set; } = "/var/lib/deskdashboard";

    public const string SettingsFileName = "settings.json";

    public string SettingsPath => Path.Combine(DataDir, SettingsFileName);
}

public sealed record SettingsSaveResult(bool Saved, IReadOnlyList<ValidationResult> Errors)
{
    public static SettingsSaveResult Ok { get; } = new(true, []);
}

/// <summary>
/// Writes the web-editable settings file (<c>settings.json</c>), which is the highest file layer of configuration
/// (plan/10-web-admin.md § Settings storage). Validates first, keeps the previous copy as <c>settings.json.bak</c>,
/// and writes atomically (temp file, then rename), so the config file watcher never sees a half-written file.
/// Consumers pick up changes through <c>IOptionsMonitor</c>.
/// </summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ILogger<SettingsStore> _logger;

    public SettingsStore(IOptions<StorageOptions> storage, ILogger<SettingsStore> logger)
    {
        Path = storage.Value.SettingsPath;
        _logger = logger;
    }

    public string Path { get; }

    public string BackupPath => Path + ".bak";

    /// <summary>Reads the whole file as JSON. Returns an empty object if it doesn't exist.</summary>
    public async Task<JsonObject> ReadAsync(CancellationToken ct = default)
    {
        if (!File.Exists(Path))
            return new JsonObject();
        await using var stream = File.OpenRead(Path);
        return (await JsonNode.ParseAsync(stream, cancellationToken: ct, documentOptions: new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }))
            as JsonObject ?? new JsonObject();
    }

    /// <summary>
    /// Validates <paramref name="value"/> (DataAnnotations) and, if valid, replaces the config section at
    /// <paramref name="sectionPath"/> (colon-separated, for example <c>"Weather:Locations:desk"</c>). Other sections are kept.
    /// </summary>
    public async Task<SettingsSaveResult> SaveSectionAsync<T>(string sectionPath, T value, CancellationToken ct = default)
        where T : notnull
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionPath);
        var errors = new List<ValidationResult>();
        if (!Validator.TryValidateObject(value, new ValidationContext(value), errors, validateAllProperties: true))
            return new SettingsSaveResult(false, errors);

        await _gate.WaitAsync(ct);
        try
        {
            var root = await ReadAsync(ct);
            var parts = sectionPath.Split(':', StringSplitOptions.RemoveEmptyEntries);
            var node = root;
            foreach (var part in parts[..^1])
            {
                if (node[part] is not JsonObject child)
                {
                    child = new JsonObject();
                    node[part] = child;
                }
                node = child;
            }
            node[parts[^1]] = JsonSerializer.SerializeToNode(value, value.GetType());
            await WriteAtomicAsync(root, ct);
            _logger.LogInformation("Saved settings section {Section}", sectionPath);
            return SettingsSaveResult.Ok;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Removes the section at <paramref name="sectionPath"/> (colon-separated), if present. Returns whether it was there.</summary>
    public async Task<bool> RemoveSectionAsync(string sectionPath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionPath);
        await _gate.WaitAsync(ct);
        try
        {
            var root = await ReadAsync(ct);
            var parts = sectionPath.Split(':', StringSplitOptions.RemoveEmptyEntries);
            JsonObject? node = root;
            foreach (var part in parts[..^1])
                node = node?[part] as JsonObject;
            if (node is null || !node.Remove(parts[^1])) return false;
            await WriteAtomicAsync(root, ct);
            _logger.LogInformation("Removed settings section {Section}", sectionPath);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Replaces the whole file (settings import). The previous file is kept as <see cref="BackupPath"/>. If
    /// <paramref name="keepSection"/> is given and the new settings lack it, the current one is carried over
    /// (so importing a backup without the admin password doesn't lock you out).
    /// </summary>
    public async Task ReplaceAllAsync(JsonObject root, string? keepSection = null, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (keepSection is not null && root[keepSection] is null && (await ReadAsync(ct))[keepSection] is { } current)
                root[keepSection] = current.DeepClone();
            await WriteAtomicAsync(root, ct);
            _logger.LogInformation("Replaced all settings (import)");
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task WriteAtomicAsync(JsonObject root, CancellationToken ct)
    {
        var dir = System.IO.Path.GetDirectoryName(Path)!;
        Directory.CreateDirectory(dir);
        var temp = System.IO.Path.Combine(dir, $".{System.IO.Path.GetFileName(Path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, root, WriteOptions, ct);
                await stream.FlushAsync(ct);
            }
            if (OperatingSystem.IsLinux())
                File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite); // 600: it holds tokens
            if (File.Exists(Path))
                File.Copy(Path, BackupPath, overwrite: true);
            File.Move(temp, Path, overwrite: true); // rename(2): atomic on the same file system
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }
}
