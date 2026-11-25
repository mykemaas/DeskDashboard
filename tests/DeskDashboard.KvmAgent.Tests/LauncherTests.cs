using System.Diagnostics;
using DeskDashboard.Contracts;
using DeskDashboard.KvmAgent.Launchers;

namespace DeskDashboard.KvmAgent.Tests;

public sealed class LauncherTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dd-launchers-" + Guid.NewGuid().ToString("N"));

    public LauncherTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private void Write(string json) => File.WriteAllText(Path.Combine(_dir, LauncherStore.FileName), json);

    // ---- Store ----------------------------------------------------------------------------------------------

    [Fact]
    public void Missing_file_is_an_empty_list()
    {
        using var store = new LauncherStore(_dir, watch: false);
        Assert.Empty(store.Launchers);
    }

    [Fact]
    public void Reads_the_documented_schema()
    {
        Write("""
            { "Launchers": [
              { "Id": "zoom", "Name": "Zoom", "Target": "%APPDATA%\\Zoom\\bin\\Zoom.exe" },
              { "Id": "outlook", "Name": "Outlook", "Target": "C:\\x\\Outlook.lnk", "IfRunning": "Activate", "OnPanel": false },
            ] }
            """);
        using var store = new LauncherStore(_dir, watch: false);

        Assert.Equal(["zoom", "outlook"], store.Launchers.Select(l => l.Id));
        Assert.Equal(IfRunning.Activate, store.Find("OUTLOOK")!.IfRunning);
        Assert.False(store.Find("outlook")!.OnPanel);
        Assert.True(store.Find("zoom")!.OnPanel);
    }

    [Theory]
    [InlineData("""{ "Launchers": [ { "Id": "a", "Name": "A", "Target": "x" }, { "Id": "A", "Name": "B", "Target": "y" } ] }""", "Duplicate")]
    [InlineData("""{ "Launchers": [ { "Id": "../x", "Name": "A", "Target": "x" } ] }""", "must be")]
    [InlineData("""{ "Launchers": [ { "Id": "a", "Name": "A", "Target": "" } ] }""", "target")]
    [InlineData("""{ not json""", "")]
    public void Bad_files_keep_the_last_good_list(string json, string expected)
    {
        Write("""{ "Launchers": [ { "Id": "good", "Name": "Good", "Target": "x" } ] }""");
        using var store = new LauncherStore(_dir, watch: false);
        Write(json);
        store.Reload();

        Assert.Equal("good", Assert.Single(store.Launchers).Id);
        var (_, error) = LauncherStore.Read(store.Path);
        Assert.Contains(expected, error);
    }

    [Fact]
    public void Save_writes_and_reloads()
    {
        using var store = new LauncherStore(_dir, watch: false);
        var changed = 0;
        store.Changed += (_, _) => changed++;
        store.Save([new Launcher { Id = "calc", Name = "Calculator", Target = "calc.exe" }]);

        Assert.Equal(1, changed);
        using var again = new LauncherStore(_dir, watch: false);
        Assert.Equal("calc", Assert.Single(again.Launchers).Id);
    }

    [Fact]
    public async Task Watcher_picks_up_edits()
    {
        using var store = new LauncherStore(_dir);
        var changed = new TaskCompletionSource();
        store.Changed += (_, _) => changed.TrySetResult();
        Write("""{ "Launchers": [ { "Id": "new", "Name": "New", "Target": "x" } ] }""");

        await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("new", Assert.Single(store.Launchers).Id);
    }

    [Fact]
    public void New_ids_are_slugs_and_unique() =>
        Assert.Equal("vs-code-2", LauncherStore.NewId("VS Code!", ["vs-code"]));

    // ---- ShellLauncher --------------------------------------------------------------------------------------

    private sealed class FakeShell : IShellOps
    {
        public HashSet<string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Shortcuts { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, nint> Running { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool ActivateWorks { get; set; } = true;
        public List<ProcessStartInfo> Started { get; } = [];
        public List<nint> Activated { get; } = [];

        public bool FileExists(string path) => Files.Contains(path);
        public bool DirectoryExists(string path) => false;
        public string? ResolveShortcut(string lnkPath) => Shortcuts.GetValueOrDefault(lnkPath);
        public IReadOnlyList<nint> WindowsOf(string exeName) => Running.TryGetValue(exeName, out var w) ? [w] : [];
        public bool Activate(nint window) { Activated.Add(window); return ActivateWorks; }
        public void Start(ProcessStartInfo start) => Started.Add(start);
    }

    private (ShellLauncher Launcher, FakeShell Shell) Launcher(params Launcher[] launchers)
    {
        var store = new LauncherStore(_dir, watch: false);
        store.Save(launchers);
        var shell = new FakeShell();
        return (new ShellLauncher(store, shell), shell);
    }

    [Fact]
    public void Unknown_ids_are_refused_and_nothing_runs()
    {
        var (launcher, shell) = Launcher(new Launcher { Id = "zoom", Name = "Zoom", Target = @"C:\Zoom\Zoom.exe" });
        var r = launcher.Launch("C:\\Windows\\System32\\cmd.exe");

        Assert.Equal(CommandOutcome.NotFound, r.Outcome);
        Assert.Empty(shell.Started);
    }

    [Fact]
    public void Missing_targets_are_refused()
    {
        var (launcher, shell) = Launcher(new Launcher { Id = "zoom", Name = "Zoom", Target = @"C:\Zoom\Zoom.exe" });
        Assert.Equal(CommandOutcome.Refused, launcher.Launch("zoom").Outcome);
        Assert.Empty(shell.Started);
    }

    [Fact]
    public void Launch_expands_variables_and_uses_shell_execute()
    {
        var exe = Environment.ExpandEnvironmentVariables(@"%WINDIR%\notepad.exe");
        var (launcher, shell) = Launcher(new Launcher { Id = "np", Name = "Notepad", Target = @"%WINDIR%\notepad.exe", Arguments = "%WINDIR%\\a.txt" });
        shell.Files.Add(exe);

        Assert.True(launcher.Launch("np").Ok);
        var start = Assert.Single(shell.Started);
        Assert.Equal(exe, start.FileName);
        Assert.True(start.UseShellExecute);
        Assert.Equal(Environment.ExpandEnvironmentVariables(@"%WINDIR%\a.txt"), start.Arguments);
        Assert.Equal(Path.GetDirectoryName(exe), start.WorkingDirectory);
    }

    [Fact]
    public void Urls_and_store_apps_launch_without_a_file_check()
    {
        var (launcher, shell) = Launcher(
            new Launcher { Id = "web", Name = "Web", Target = "zoommtg://zoom.us/join?confno=1" },
            new Launcher { Id = "teams", Name = "Teams", Target = @"shell:AppsFolder\MSTeams_8wekyb3d8bbwe!MSTeams", IfRunning = IfRunning.Activate });

        Assert.True(launcher.Launch("web").Ok);
        Assert.True(launcher.Launch("teams").Ok);
        Assert.Equal(2, shell.Started.Count);
    }

    [Fact]
    public void IfRunning_activate_brings_the_window_forward_instead_of_launching()
    {
        var (launcher, shell) = Launcher(new Launcher { Id = "z", Name = "Zoom", Target = @"C:\Zoom\Zoom.exe", IfRunning = IfRunning.Activate });
        shell.Files.Add(@"C:\Zoom\Zoom.exe");
        shell.Running["Zoom"] = 42;

        var r = launcher.Launch("z");
        Assert.True(r.Ok);
        Assert.Equal([(nint)42], shell.Activated);
        Assert.Empty(shell.Started);
    }

    [Fact]
    public void IfRunning_activate_launches_when_windows_refuses_focus()
    {
        var (launcher, shell) = Launcher(new Launcher { Id = "z", Name = "Zoom", Target = @"C:\Zoom\Zoom.exe", IfRunning = IfRunning.Activate });
        shell.Files.Add(@"C:\Zoom\Zoom.exe");
        shell.Running["Zoom"] = 42;
        shell.ActivateWorks = false;

        Assert.True(launcher.Launch("z").Ok);
        Assert.Single(shell.Started);
    }

    [Fact]
    public void IfRunning_ignore_and_shortcuts()
    {
        var (launcher, shell) = Launcher(new Launcher { Id = "o", Name = "Outlook", Target = @"C:\x\Outlook.lnk", IfRunning = IfRunning.Ignore });
        shell.Files.Add(@"C:\x\Outlook.lnk");
        shell.Shortcuts[@"C:\x\Outlook.lnk"] = @"C:\Office\OUTLOOK.EXE";
        shell.Running["OUTLOOK"] = 7;

        var r = launcher.Launch("o");
        Assert.True(r.Ok);
        Assert.Contains("already running", r.Message);
        Assert.Empty(shell.Started);
    }

    // ---- Publisher ------------------------------------------------------------------------------------------

    [Fact]
    public async Task Publisher_sends_icons_before_the_list_and_only_new_icons_after_a_change()
    {
        using var store = new LauncherStore(_dir, watch: false);
        store.Save([new Launcher { Id = "a", Name = "A", Target = "a.exe" }, new Launcher { Id = "u", Name = "Url", Target = "https://x" }]);
        var sent = new List<(string Method, object Payload)>();
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0, 0, 0, 0, 1 };
        var publisher = new LauncherPublisher(store, (m, p) => { sent.Add((m, p)); return Task.CompletedTask; },
            l => l.Id == "a" ? png : null);

        await publisher.PublishAsync(allIcons: true);
        Assert.Equal(["Icon", "Launchers"], sent.Select(s => s.Method));
        var list = (LauncherListDto)sent[1].Payload;
        Assert.NotNull(list.Launchers[0].IconHash);
        Assert.Null(list.Launchers[1].IconHash);
        Assert.Null(list.Validate());

        sent.Clear();
        await publisher.PublishAsync(allIcons: false);
        Assert.Equal(["Launchers"], sent.Select(s => s.Method));

        sent.Clear();
        await publisher.PublishAsync(allIcons: true); // a reconnect: the Pi may have restarted, send them again
        Assert.Equal(["Icon", "Launchers"], sent.Select(s => s.Method));
    }
}
