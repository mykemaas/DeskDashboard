using System.Text.Json;
using DeskDashboard.Contracts;
using DeskDashboard.Core.PcControl;
using DeskDashboard.Core.Settings;
using Microsoft.Extensions.Options;

namespace DeskDashboard.Core.Tests;

public sealed class PcControlTests : IDisposable
{
    private readonly string _dataDir = Path.Combine(Path.GetTempPath(), "dd-pc-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dataDir)) Directory.Delete(_dataDir, recursive: true);
    }

    private PcControlState Create() => new(Options.Create(new StorageOptions { DataDir = _dataDir }));

    internal static byte[] Png(int size = 100)
    {
        var b = new byte[size];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(b, 0);
        return b;
    }

    private static LauncherListDto List(params string[] ids) =>
        new(ids.Select(id => new LauncherDto(id, id.ToUpperInvariant(), null, true)).ToList());

    // ---- Contracts ------------------------------------------------------------------------------------------

    [Fact]
    public void New_messages_round_trip()
    {
        var audio = new AudioStateDto(42, true, "Speakers (Realtek)");
        Assert.Equal(audio, JsonSerializer.Deserialize(JsonSerializer.Serialize(audio, ContractsJsonContext.Default.AudioStateDto), ContractsJsonContext.Default.AudioStateDto));

        var list = new LauncherListDto([new LauncherDto("zoom", "Zoom", "0123456789abcdef", true)]);
        var back = JsonSerializer.Deserialize(JsonSerializer.Serialize(list, ContractsJsonContext.Default.LauncherListDto), ContractsJsonContext.Default.LauncherListDto)!;
        Assert.Equal(list.Launchers, back.Launchers);

        var result = new CommandResult(CommandOutcome.NotFound, "No launcher 'x'.");
        var json = JsonSerializer.Serialize(result, ContractsJsonContext.Default.CommandResult);
        Assert.Contains("\"outcome\":\"NotFound\"", json);
        Assert.DoesNotContain("\"ok\"", json, StringComparison.OrdinalIgnoreCase);

        var icon = new IconDto("0123456789abcdef", Png());
        var iconBack = JsonSerializer.Deserialize(JsonSerializer.Serialize(icon, ContractsJsonContext.Default.IconDto), ContractsJsonContext.Default.IconDto)!;
        Assert.Equal(icon.Png, iconBack.Png);
    }

    [Fact]
    public void Validation()
    {
        Assert.NotNull(new AudioStateDto(101, false, null).Validate());
        Assert.Null(new AudioStateDto(0, false, null).Validate());
        Assert.Contains("Duplicate", List("a", "A").Validate());
        Assert.NotNull(new LauncherListDto([new LauncherDto("", "x", null, true)]).Validate());
        Assert.NotNull(new LauncherListDto([new LauncherDto("a", "x", "NOT-A-HASH", true)]).Validate());
        Assert.NotNull(new IconDto("0123456789abcdef", [1, 2, 3, 4, 5, 6, 7, 8, 9]).Validate()); // not a PNG
        Assert.NotNull(new IconDto("0123456789abcdef", Png(IconDto.MaxBytes + 1)).Validate());
        Assert.False(IconDto.IsHash("../../etc/passwd"));
    }

    // ---- State ----------------------------------------------------------------------------------------------

    [Fact]
    public void Audio_and_launchers_are_kept_per_machine_and_changes_raise_events()
    {
        var pc = Create();
        var changed = new List<string>();
        pc.Changed += (_, id) => changed.Add(id);

        Assert.Null(pc.SetAudio("work", new AudioStateDto(30, false, "Headset")));
        Assert.Null(pc.SetAudio("work", new AudioStateDto(30, false, "Headset"))); // same: no event
        Assert.Null(pc.SetLaunchers("home", List("steam", "spotify")));
        Assert.Null(pc.SetLaunchers("home", List("steam", "spotify")));

        Assert.Equal(["work", "home"], changed);
        Assert.Equal(30, pc.Get("work").Audio!.Volume);
        Assert.Empty(pc.Get("work").Launchers);
        Assert.Equal(["steam", "spotify"], pc.Get("home").Launchers.Select(l => l.Id));
        Assert.Null(pc.Get("home").Audio);
    }

    [Fact]
    public void Invalid_updates_are_rejected_without_changing_state()
    {
        var pc = Create();
        pc.SetAudio("work", new AudioStateDto(30, false, null));

        Assert.NotNull(pc.SetAudio("work", new AudioStateDto(-1, false, null)));
        Assert.Equal(30, pc.Get("work").Audio!.Volume);
    }

    [Fact]
    public void Clearing_audio_keeps_the_launchers()
    {
        var pc = Create();
        pc.SetAudio("work", new AudioStateDto(30, false, null));
        pc.SetLaunchers("work", List("zoom"));
        pc.ClearAudio("work");

        Assert.Null(pc.Get("work").Audio);
        Assert.Single(pc.Get("work").Launchers);
    }

    [Fact]
    public void Icons_are_cached_on_disk_once()
    {
        var pc = Create();
        var added = 0;
        pc.IconAdded += (_, _) => added++;

        Assert.Null(pc.AddIcon(new IconDto("0123456789abcdef", Png())));
        Assert.Null(pc.AddIcon(new IconDto("0123456789abcdef", Png())));

        Assert.Equal(1, added);
        Assert.True(pc.HasIcon("0123456789abcdef"));
        Assert.True(File.Exists(Path.Combine(_dataDir, "icons", "0123456789abcdef.png")));
        Assert.True(Create().HasIcon("0123456789abcdef")); // survives a restart
        Assert.Null(pc.IconPath("../secret"));
    }
}
