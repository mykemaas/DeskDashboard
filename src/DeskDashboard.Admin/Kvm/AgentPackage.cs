using System.IO.Compression;
using DeskDashboard.Core.Kvm;
using Microsoft.AspNetCore.Hosting;

namespace DeskDashboard.Admin.Kvm;

/// <summary>
/// The Windows agent as a per-PC zip for the admin KVM page: KvmAgent.exe (which installs itself when double-clicked)
/// and README.txt from <c>&lt;ContentRoot&gt;/agent</c> (deploy.ps1 puts them there), plus that PC's appsettings.json
/// with its token. No scripts: a downloaded batch file launching PowerShell is what endpoint protection flags.
/// </summary>
public sealed class AgentPackage(IWebHostEnvironment env)
{
    /// <summary>ddstatus.exe is the Claude Code status line relay (Phase 5B); a package built before it simply lacks it.</summary>
    private static readonly string[] Files = ["KvmAgent.exe", "ddstatus.exe", "README.txt"];

    public string Directory { get; } = Path.Combine(env.ContentRootPath, "agent");

    public bool IsAvailable => Files.All(f => File.Exists(Path.Combine(Directory, f)));

    /// <summary>The package's build ("0.1.0+f3f8f3b"), or null if there's no package on this machine.</summary>
    public string? Version
    {
        get
        {
            var file = Path.Combine(Directory, "version.txt");
            return IsAvailable && File.Exists(file) ? DeskDashboard.Contracts.AgentVersion.Short(File.ReadLines(file).FirstOrDefault()) : null;
        }
    }

    /// <summary>"0.1.0 (built 2026-11-25 07:10)", or null if there's no package on this machine.</summary>
    public string? Describe()
    {
        if (!IsAvailable) return null;
        var lines = File.Exists(Path.Combine(Directory, "version.txt"))
            ? File.ReadAllLines(Path.Combine(Directory, "version.txt"))
            : [];
        var version = lines.ElementAtOrDefault(0) is { } v ? DeskDashboard.Contracts.AgentVersion.Short(v) : "unknown version";
        return lines.ElementAtOrDefault(1) is { } built ? $"{version} (built {built})" : version;
    }

    private (DateTime Stamp, string Hash)? _hash;

    /// <summary>The full version line from version.txt ("0.1.0+f3f8f3b"), or null without a package.</summary>
    public string? FullVersion
    {
        get
        {
            var file = Path.Combine(Directory, "version.txt");
            return IsAvailable && File.Exists(file) ? File.ReadLines(file).FirstOrDefault()?.Trim() : null;
        }
    }

    /// <summary>When the package was built (UTC, version.txt's third line; deploy.ps1 writes it), or null for an older package.</summary>
    public DateTimeOffset? BuiltAt
    {
        get
        {
            var file = Path.Combine(Directory, "version.txt");
            if (!IsAvailable || !File.Exists(file)) return null;
            return File.ReadLines(file).ElementAtOrDefault(2) is { } line
                && DateTimeOffset.TryParse(line.Trim(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var t) ? t : null;
        }
    }

    /// <summary>KvmAgent.exe's SHA-256 as lower-case hex, cached until the file changes. Null without a package.</summary>
    public string? ExeSha256()
    {
        var exe = Path.Combine(Directory, "KvmAgent.exe");
        if (!File.Exists(exe)) return null;
        var stamp = File.GetLastWriteTimeUtc(exe);
        if (_hash is { } h && h.Stamp == stamp) return h.Hash;
        using var stream = File.OpenRead(exe);
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream));
        _hash = (stamp, hash);
        return hash;
    }

    /// <summary>"DeskDashboard-KvmAgent-work.zip".</summary>
    public static string FileName(KvmMachine machine) => $"DeskDashboard-KvmAgent-{machine.Id}.zip";

    /// <summary>Writes the zip for <paramref name="machine"/> to a temp file and returns its path (the caller deletes it).</summary>
    public async Task<string> BuildAsync(KvmMachine machine, string dashboardUrl, CancellationToken ct)
    {
        var path = Path.Combine(Path.GetTempPath(), $"kvmagent-{machine.Id}-{Guid.NewGuid():N}.zip");
        await using (var file = File.Create(path))
        await using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
        {
            foreach (var name in Files)
            {
                if (name == "ddstatus.exe" && !File.Exists(Path.Combine(Directory, name))) continue;
                // KvmAgent.exe is already compressed (single-file compression): storing it is much faster on the Pi.
                // ddstatus.exe isn't (it must start fast), so it's worth compressing here.
                var level = name == "KvmAgent.exe" ? CompressionLevel.NoCompression : CompressionLevel.Optimal;
                await zip.CreateEntryFromFileAsync(Path.Combine(Directory, name), name, level, ct);
            }
            var config = zip.CreateEntry("appsettings.json", CompressionLevel.Optimal);
            await using var writer = new StreamWriter(await config.OpenAsync(ct));
            await writer.WriteAsync(AgentConfigFile.Build(machine, dashboardUrl));
        }
        return path;
    }
}
