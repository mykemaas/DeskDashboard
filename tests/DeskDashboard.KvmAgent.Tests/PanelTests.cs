using System.Text.Json.Nodes;
using DeskDashboard.Contracts;
using DeskDashboard.KvmAgent.Actions;
using DeskDashboard.KvmAgent.Panels;
using Microsoft.Extensions.Time.Testing;

namespace DeskDashboard.KvmAgent.Tests;

public sealed class PanelTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dd-panels-" + Guid.NewGuid().ToString("N"));

    public PanelTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    // ---- Fakes ------------------------------------------------------------------------------------------------

    private static readonly WindowInfo ZoomMeeting = new(1, 10, "Zoom.exe", "Zoom Meeting");
    private static readonly WindowInfo ZoomHome = new(2, 10, "Zoom.exe", "Zoom Workplace");
    private static readonly WindowInfo Code = new(3, 20, "Code.exe", "main.cs - VS Code");
    private static readonly WindowInfo Sc2 = new(4, 30, "SC2_x64.exe", "StarCraft II");
    private static readonly WindowInfo Teams = new(5, 40, "ms-teams.exe", "Chat | Microsoft Teams", "MSTeams_8wekyb3d8bbwe");
    private static readonly WindowInfo Notepad = new(6, 50, "notepad.exe", "Untitled - Notepad");

    private sealed class FakeWindows : IWindowSystem
    {
        public List<WindowInfo> Windows { get; } = [];
        public WindowInfo? Front { get; set; }
        public bool AllowFocus { get; set; } = true;
        public HashSet<nint> Minimized { get; } = [];
        public List<string> Log { get; } = [];

        public (IReadOnlyList<WindowInfo> Windows, WindowInfo? Foreground) Scan() => ([.. Windows], Front);
        public nint Foreground() => Front?.Handle ?? 0;
        public bool IsMinimized(nint window) => Minimized.Contains(window);

        public bool Focus(nint window)
        {
            Log.Add($"focus {window}");
            if (!AllowFocus) return false;
            Front = Windows.First(w => w.Handle == window);
            Minimized.Remove(window);
            return true;
        }

        public void Minimize(nint window)
        {
            Log.Add($"minimize {window}");
            Minimized.Add(window);
        }
    }

    private sealed class FakeMic : IMicUsage
    {
        public MicUsers Users { get; set; } = MicUsers.None;
        public MicUsers Read() => Users;
    }

    private sealed class FakeInput(FakeWindows windows) : IInputSender, ILauncherRunner, IUrlOpener
    {
        public List<string> Sent { get; } = [];
        public void SendChord(KeyChord chord, bool scanCodes) => Sent.Add($"{(windows.Front?.Process ?? "none")}: chord {chord.Key:X2}{(scanCodes ? " sc" : "")}");
        public Task TypeAsync(string text, int charDelayMs, bool scanCodes, CancellationToken ct) { Sent.Add($"{(windows.Front?.Process ?? "none")}: type {text}{(scanCodes ? " sc" : "")}"); return Task.CompletedTask; }
        public Task<CommandResult> LaunchAsync(string launcherId, CancellationToken ct) => Task.FromResult(CommandResult.Done);
        public CommandResult Open(string url) => CommandResult.Done;
    }

    private const string ZoomJson = """
        { "Id": "zoom", "Name": "Zoom", "Match": { "Process": "zoom.exe", "WindowTitle": "^Zoom Meeting", "Mode": "WindowExists" }, "Priority": 100,
          "Buttons": [ { "Id": "mute", "Label": "Mute", "Icon": "mic-off", "Action": { "Keys": "Alt+A" } } ] }
        """;
    private const string CodeJson = """
        { "Id": "code", "Name": "VS Code", "Match": { "Process": "Code.exe" }, "Priority": 50,
          "Buttons": [ { "Id": "build", "Label": "Build", "Action": { "Keys": "Ctrl+Shift+B" } } ] }
        """;
    private const string Sc2Json = """
        { "Id": "sc2", "Name": "SC2", "Match": { "Process": "SC2_x64.exe", "Mode": "Foreground" }, "Priority": 50, "Game": true,
          "Groups": [ { "Name": "Economy", "Buttons": [ { "Id": "min", "Label": "+5000 minerals", "Icon": "custom:minerals.png", "Action": { "Chat": "SpectralTiger" } } ] } ] }
        """;
    private const string TeamsJson = """
        { "Id": "teams", "Name": "Teams", "Match": { "Process": "ms-teams.exe", "Mode": "WindowExists", "MicInUse": true }, "Priority": 100,
          "Buttons": [
            { "Id": "mute", "Label": "Mute", "Action": { "Keys": "Win+Alt+K" } },
            { "Id": "cam", "Label": "Camera", "Action": { "Keys": "Ctrl+Shift+O", "Focus": "Profile", "RestoreFocus": true, "FocusSettleMs": 0 } } ] }
        """;

    private PanelStore Store(params string[] profiles)
    {
        File.WriteAllText(Path.Combine(_dir, PanelStore.FileName), $$"""{ "Profiles": [ {{string.Join(",", profiles)}} ] }""");
        var store = new PanelStore(_dir, watch: false);
        Assert.Null(store.LastError);
        return store;
    }

    private static WindowSnapshot Snap(WindowInfo? front, params WindowInfo[] windows) =>
        new([.. windows], front, MicUsers.None, new Dictionary<nint, DateTimeOffset>());

    // ---- Store and templates ----------------------------------------------------------------------------------

    [Fact]
    public void Templates_all_compile_and_fit_the_panel_contract()
    {
        Assert.Equal(["Teams", "Zoom", "Slack huddle", "StarCraft II Cheats", "VS Code"], PanelTemplates.All.Select(p => p.Name));
        foreach (var t in PanelTemplates.All)
        {
            var (compiled, error) = CompiledProfile.Compile(t);
            Assert.True(compiled is not null, $"{t.Id}: {error}");
            Assert.Null(compiled!.ToDto(i => i).Validate());
        }
        var sc2 = PanelTemplates.All.Single(p => p.Id == "sc2-cheats");
        Assert.True(sc2.Game);
        Assert.Equal(["Combat", "Economy", "Tech", "Game", "Story"], sc2.AllGroups.Select(g => g.Name));
        Assert.Equal(22, sc2.AllGroups.Sum(g => g.Buttons.Count));
    }

    [Theory]
    [InlineData("""{ "Id": "x", "Name": "X", "Match": { "Process": "" }, "Buttons": [] }""", "Match.Process")]
    [InlineData("""{ "Id": "x", "Name": "X", "Match": { "Process": "a.exe", "WindowTitle": "(" }, "Buttons": [] }""", "regex")]
    [InlineData("""{ "Id": "x", "Name": "X", "Match": { "Process": "a.exe" }, "Buttons": [ { "Id": "b", "Label": "B", "Action": { "Keys": "Ctrl+Nope" } } ] }""", "button 'b'")]
    [InlineData("""{ "Id": "x", "Name": "X", "Match": { "Process": "a.exe" }, "Buttons": [ { "Id": "b", "Label": "B", "Action": { "Keys": "A" } }, { "Id": "B", "Label": "B", "Action": { "Keys": "A" } } ] }""", "duplicate")]
    public void Bad_profiles_are_explained_and_the_last_good_ones_kept(string profile, string expected)
    {
        using var store = Store(ZoomJson);
        File.WriteAllText(store.Path, $$"""{ "Profiles": [ {{profile}} ] }""");
        store.Reload();

        Assert.Contains(expected, store.LastError, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("zoom", Assert.Single(store.Compiled).Id);
    }

    [Fact]
    public void Save_round_trips_and_keeps_action_options()
    {
        using var store = Store(TeamsJson, Sc2Json);
        store.Save([.. store.Profiles]);
        using var again = new PanelStore(_dir, watch: false);

        var cam = again.Compiled[0].Find("cam")!.Value.Action;
        Assert.True(cam.Options.FocusProfile);
        Assert.True(cam.Options.RestoreFocus);
        Assert.Equal("Economy", again.Profiles[1].AllGroups[0].Name);
    }

    // ---- Matching ---------------------------------------------------------------------------------------------

    [Fact]
    public void Window_exists_keeps_zoom_while_another_app_is_in_front_and_priority_wins()
    {
        using var store = Store(ZoomJson, CodeJson);

        Assert.Equal("code", ProfileMatcher.Match(store.Compiled, Snap(Code, Code, ZoomHome))?.Profile.Id); // Zoom's home window: no meeting
        var m = ProfileMatcher.Match(store.Compiled, Snap(Code, Code, ZoomHome, ZoomMeeting))!;
        Assert.Equal("zoom", m.Profile.Id); // 100 beats 50
        Assert.Equal(ZoomMeeting.Handle, m.Window.Handle);
        Assert.Null(ProfileMatcher.Match(store.Compiled, Snap(Notepad, Notepad)));
    }

    [Fact]
    public void Foreground_mode_needs_the_app_in_front()
    {
        using var store = Store(Sc2Json);
        Assert.Equal("sc2", ProfileMatcher.Match(store.Compiled, Snap(Sc2, Sc2))?.Profile.Id);
        Assert.Null(ProfileMatcher.Match(store.Compiled, Snap(Notepad, Sc2, Notepad)));
    }

    [Fact]
    public void Mic_in_use_by_package_family_or_exe()
    {
        using var store = Store(TeamsJson);
        var noMic = Snap(Notepad, Teams, Notepad);
        Assert.Null(ProfileMatcher.Match(store.Compiled, noMic));

        var packaged = noMic with { Mic = new MicUsers(new HashSet<string>(), new HashSet<string> { "MSTeams_8wekyb3d8bbwe" }) };
        Assert.Equal("teams", ProfileMatcher.Match(store.Compiled, packaged)?.Profile.Id);

        var desktop = noMic with { Mic = new MicUsers(new HashSet<string> { "MS-TEAMS.EXE" }, new HashSet<string>()) };
        Assert.Equal("teams", ProfileMatcher.Match(store.Compiled, desktop)?.Profile.Id);
    }

    [Fact]
    public void Equal_priority_goes_to_the_most_recently_in_front()
    {
        using var store = Store(ZoomJson, TeamsJson.Replace("\"MicInUse\": true", "\"MicInUse\": false"));
        var t0 = DateTimeOffset.UnixEpoch;
        var s = new WindowSnapshot([ZoomMeeting, Teams, Notepad], Notepad, MicUsers.None,
            new Dictionary<nint, DateTimeOffset> { [ZoomMeeting.Handle] = t0, [Teams.Handle] = t0.AddSeconds(5) });
        Assert.Equal("teams", ProfileMatcher.Match(store.Compiled, s)?.Profile.Id);
    }

    // ---- Service: debounce, publishing, invoking --------------------------------------------------------------

    private (PanelService Service, FakeWindows Windows, FakeMic Mic, FakeInput Input, FakeTimeProvider Time, List<object> Pushed) Service(PanelStore store)
    {
        var windows = new FakeWindows();
        var mic = new FakeMic();
        var input = new FakeInput(windows);
        var time = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        var pushed = new List<object>();
        var runner = new ActionRunner(input, input, input, null);
        var service = new PanelService(store, windows, mic, runner, (_, payload) => { lock (pushed) pushed.Add(payload); return Task.CompletedTask; }, time: time);
        return (service, windows, mic, input, time, pushed);
    }

    private static async Task Settle()
    {
        for (var i = 0; i < 20; i++) await Task.Delay(5);
    }

    private static string? LastProfile(List<object> pushed)
    {
        lock (pushed) return pushed.OfType<ActiveProfileDto>().LastOrDefault()?.Profile?.Id;
    }

    [Fact]
    public async Task A_profile_is_published_only_after_the_debounce_and_quick_alt_tabs_dont_flicker()
    {
        using var store = Store(CodeJson);
        var (service, windows, _, _, time, pushed) = Service(store);
        windows.Windows.AddRange([Code, Notepad]);
        windows.Front = Notepad;
        service.Evaluate();
        await Settle();
        Assert.Single(pushed.OfType<ActiveProfileDto>()); // "none", once, at start
        Assert.Null(LastProfile(pushed));

        windows.Front = Code;
        service.Evaluate();
        time.Advance(TimeSpan.FromSeconds(1));
        windows.Front = Notepad; // Alt-Tab away within 1.5 s
        service.Evaluate();
        time.Advance(TimeSpan.FromSeconds(1));
        service.Evaluate();
        await Settle();
        Assert.Single(pushed.OfType<ActiveProfileDto>());

        windows.Front = Code;
        service.Evaluate();
        time.Advance(TimeSpan.FromSeconds(1.5));
        service.Evaluate();
        await Settle();
        Assert.Equal("code", LastProfile(pushed));
        Assert.Equal("code", service.Active?.Id);
    }

    [Fact]
    public async Task Custom_png_icons_go_before_the_profile()
    {
        File.WriteAllBytes(Path.Combine(_dir, "minerals.png"), [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3]);
        using var store = Store(Sc2Json);
        var (service, windows, _, _, time, pushed) = Service(store);
        windows.Windows.Add(Sc2);
        windows.Front = Sc2;
        service.Evaluate();
        time.Advance(PanelService.Debounce);
        service.Evaluate();
        await Settle();

        var icon = Assert.IsType<IconDto>(pushed[0]);
        var profile = Assert.IsType<ActiveProfileDto>(pushed[1]).Profile!;
        Assert.Equal("png:" + icon.Hash, profile.FindButton("min")!.Icon);
    }

    private static async Task Activate(PanelService service, FakeTimeProvider time)
    {
        service.Evaluate();
        time.Advance(PanelService.Debounce);
        service.Evaluate();
        await Settle();
    }

    [Fact]
    public async Task Buttons_are_refused_unless_their_profile_is_active()
    {
        using var store = Store(Sc2Json, CodeJson);
        var (service, windows, _, input, time, _) = Service(store);
        windows.Windows.AddRange([Sc2, Code]);
        windows.Front = Sc2;
        await Activate(service, time);

        Assert.Equal(CommandOutcome.NotActive, (await service.InvokeAsync("code", "build")).Outcome);
        Assert.Equal(CommandOutcome.NotFound, (await service.InvokeAsync("sc2", "nope")).Outcome);

        var ok = await service.InvokeAsync("sc2", "min");
        Assert.True(ok.Ok, ok.Message);
        Assert.Equal(["SC2_x64.exe: chord 0D sc", "SC2_x64.exe: type SpectralTiger sc", "SC2_x64.exe: chord 0D sc"], input.Sent); // Game: scan codes

        // The game lost focus but the debounce hasn't caught up: a late tap must not type into the other app.
        windows.Front = Code;
        input.Sent.Clear();
        var late = await service.InvokeAsync("sc2", "min");
        Assert.Equal(CommandOutcome.NotActive, late.Outcome);
        Assert.Empty(input.Sent);
    }

    [Fact]
    public async Task Window_exists_profiles_send_without_focus()
    {
        using var store = Store(ZoomJson);
        var (service, windows, _, input, time, _) = Service(store);
        windows.Windows.AddRange([ZoomMeeting, Code]);
        windows.Front = Code;
        await Activate(service, time);

        Assert.True((await service.InvokeAsync("zoom", "mute")).Ok);
        Assert.Equal(["Code.exe: chord 41"], input.Sent); // Zoom's global shortcut, typed wherever focus is
        Assert.Empty(windows.Log);
    }

    [Fact]
    public async Task Focus_profile_brings_the_window_forward_then_restores_focus_and_minimised_state()
    {
        using var store = Store(TeamsJson);
        var (service, windows, mic, input, time, _) = Service(store);
        windows.Windows.AddRange([Teams, Code]);
        windows.Front = Code;
        windows.Minimized.Add(Teams.Handle);
        mic.Users = new MicUsers(new HashSet<string>(), new HashSet<string> { "MSTeams_8wekyb3d8bbwe" });
        await Activate(service, time);

        var r = await service.InvokeAsync("teams", "cam");
        Assert.True(r.Ok, r.Message);
        Assert.Equal(["ms-teams.exe: chord 4F"], input.Sent); // typed into Teams
        Assert.Equal([$"focus {Teams.Handle}", $"minimize {Teams.Handle}", $"focus {Code.Handle}"], windows.Log);
        Assert.Equal(Code.Handle, windows.Front!.Handle);
    }

    [Fact]
    public async Task Refused_focus_types_nothing()
    {
        using var store = Store(TeamsJson);
        var (service, windows, mic, input, time, _) = Service(store);
        windows.Windows.AddRange([Teams, Code]);
        windows.Front = Code;
        windows.AllowFocus = false;
        mic.Users = new MicUsers(new HashSet<string> { "ms-teams.exe" }, new HashSet<string>());
        await Activate(service, time);

        Assert.Equal(CommandOutcome.NotForeground, (await service.InvokeAsync("teams", "cam")).Outcome);
        Assert.Empty(input.Sent);
    }

    [Fact]
    public void Game_profiles_send_every_input_step_as_scan_codes()
    {
        var multi = AgentAction.Parse(System.Text.Json.JsonDocument.Parse("""{ "Multi": [ { "Keys": "A" }, { "Url": "https://x.y" } ] }""").RootElement).Action!;
        var sc = multi.WithScanCodes();
        Assert.True(sc.Steps[0].Options.UseScanCodes);
        Assert.False(sc.Steps[1].Options.UseScanCodes);
        Assert.True(sc.SendsInput);
    }

    [Theory]
    [InlineData(true, true, false, Keys.M, "Ctrl+Shift+M")]
    [InlineData(false, false, true, Keys.D4, "Alt+4")]
    [InlineData(false, false, false, Keys.F5, "F5")]
    [InlineData(true, false, false, Keys.Return, "Ctrl+Enter")]
    public void Recorded_keys_read_back_as_the_same_chord(bool ctrl, bool shift, bool alt, Keys key, string expected)
    {
        // What the recorder does with a key the hook saw: name it as Keys does, then normalise for the Keys action.
        var text = KeySequence.Normalize(DeskDashboard.KvmAgent.Settings.HotkeyText.From(ctrl, alt, shift, false, key.ToString())!);
        Assert.Equal(expected, text);
        Assert.NotNull(KeyChord.Parse(text));
    }

    [Fact]
    public void Editor_action_json_keeps_unknown_options()
    {
        // What PanelsPage writes: the type key first, Focus options, other options kept.
        var action = new JsonObject { ["Keys"] = "Ctrl+Shift+O", ["Focus"] = "Profile", ["DelayMs"] = 40 };
        var (parsed, error) = AgentAction.Parse(System.Text.Json.JsonSerializer.SerializeToElement(action));
        Assert.Null(error);
        Assert.True(parsed!.Options.FocusProfile);
        Assert.Equal(40, parsed.Options.DelayMs);
    }
}
